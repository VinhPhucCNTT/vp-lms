using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assignments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Learning;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class InstructorLessonManagementTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task ModuleCountsMatchTheUnpagedEligibleListAndFollowPersistedCreation()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var moduleId = api.Encode(data.MainModule.Id);
        var moduleUrl = $"/api/course/instructor/{api.Encode(data.Course.Id)}/modules";
        await using (var db = await api.OpenDbAsync())
        {
            var module = await db.CourseModules.SingleAsync(m => m.Id == data.MainModule.Id);
            db.Assignments.Add(new Assignment
            {
                ActivityId = data.SecondActivity.Id, SubmissionType = SubmissionType.Text, InstructionsMD = "Assignment"
            });
            module.Activities.Add(new CourseActivity
            {
                Title = "Draft problem", Type = ActivityType.Problem, OrderIndex = 21,
                Problem = new CodingProblem { ProblemStatementMarkdown = "", FunctionSignature = "" }
            });
            module.Activities.Add(new CourseActivity
            {
                Title = "Draft lesson", Type = ActivityType.Lesson, OrderIndex = 22,
                Lesson = new Lesson { ContentMarkdown = "" }
            });
            module.Activities.Add(new CourseActivity { Title = "Missing subtype", Type = ActivityType.Lesson, OrderIndex = 23 });
            module.Activities.Add(new CourseActivity
            {
                Title = "Deleted subtype", Type = ActivityType.Lesson, OrderIndex = 24,
                Lesson = new Lesson { ContentMarkdown = "", IsDeleted = true }
            });
            module.Activities.Add(new CourseActivity
            {
                Title = "Mixed subtypes", Type = ActivityType.Lesson, OrderIndex = 25,
                Lesson = new Lesson { ContentMarkdown = "" },
                Assignment = new Assignment { SubmissionType = SubmissionType.Text, InstructionsMD = "Wrong subtype" }
            });
            await db.SaveChangesAsync();
        }

        using var log = new CommandLog();
        await using var host = api.WithLogger(log);
        using var monitored = await api.LoginAsync(data.Owner.Email, WorkspaceData.Password,
            host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }));
        log.Commands.Clear();

        var modules = await ReadAsync<PaginatedResponse<ManagedModuleResponse>>(monitored.GetAsync(moduleUrl));
        Assert.Equal(3, modules.Data.Count);
        Assert.Equal(0, Assert.Single(modules.Data, m => m.Id == api.Encode(data.EmptyModule.Id)).ActivityCount);
        Assert.Equal(0, Assert.Single(modules.Data, m => m.Id == api.Encode(data.DraftModule.Id)).ActivityCount);
        Assert.Equal(5, Assert.Single(modules.Data, m => m.Id == moduleId).ActivityCount);
        Assert.Equal(3, log.Commands.Count);
        Assert.Contains("count(", Assert.Single(log.Commands, sql => sql.Contains("FROM course_activities")), StringComparison.OrdinalIgnoreCase);

        var pagedActivities = await ReadAsync<PaginatedResponse<InstructorActivityResponse>>(
            owner.GetAsync(Activities(moduleId) + "?pageNumber=2&pageSize=1"));
        Assert.Single(pagedActivities.Data);
        Assert.Equal(5, pagedActivities.MaxCount);

        async Task<int> ReadCount() => (await ReadAsync<PaginatedResponse<ManagedModuleResponse>>(
            owner.GetAsync(moduleUrl + "?pageNumber=3&pageSize=1"))).Data.Single(m => m.Id == moduleId).ActivityCount;

        Assert.Equal(5, await ReadCount());
        var operation = Guid.NewGuid();
        var request = new LessonCreateRequest("Created lesson", "", operation);
        var created = await ReadAsync<ManagedLessonResponse>(Create(owner, csrf, moduleId, request));
        Assert.Equal(6, await ReadCount());
        Assert.Equal(created, (await Recover(owner, moduleId, operation)).Lesson);
        Assert.Equal(6, await ReadCount());
        Assert.Equal(created, await ReadAsync<ManagedLessonResponse>(Create(owner, csrf, moduleId, request)));
        Assert.Equal(6, await ReadCount());
    }

    private sealed class CommandLog : ILoggerProvider, ILogger
    {
        internal ConcurrentQueue<string> Commands { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (eventId == RelationalEventId.CommandExecuted)
                Commands.Enqueue(formatter(state, exception));
        }
    }

    [Fact]
    public async Task ManagementRequiresActualLiveOwnershipRoleAndAntiforgery()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var admin = await data.LoginAsync(await data.AddAdminAsync());
        using var student = await data.LoginAsync(data.Student);
        using var anonymous = api.CreateClient();
        var module = api.Encode(data.MainModule.Id);
        var lesson = api.Encode(data.FirstActivity.Id);
        var request = new LessonCreateRequest("Lesson", "", Guid.NewGuid());

        async Task AssertDenied(HttpClient client, string? csrf, HttpStatusCode status, bool includeReads)
        {
            if (includeReads)
            {
                await ExpectAsync(client.GetAsync(Activities(module)), status);
                await ExpectAsync(client.GetAsync(Detail(lesson)), status);
                await ExpectAsync(client.GetAsync(Recovery(module, request.CreationOperationId!.Value)), status);
            }
            await ExpectAsync(Create(client, csrf, module, request), status);
            await ExpectAsync(Edit(client, csrf, lesson, "Denied", "Denied"), status);
            await ExpectAsync(Publish(client, csrf, lesson, false), status);
        }
        await AssertDenied(anonymous, null, HttpStatusCode.Unauthorized, true);
        await AssertDenied(student, await CsrfAsync(student), HttpStatusCode.Forbidden, true);
        await AssertDenied(other, await CsrfAsync(other), HttpStatusCode.NotFound, true);
        await AssertDenied(admin, await CsrfAsync(admin), HttpStatusCode.NotFound, true);
        await AssertDenied(owner, null, HttpStatusCode.BadRequest, false);
        var csrf = await CsrfAsync(owner);
        await AssertDenied(owner, "invalid", HttpStatusCode.BadRequest, false);

        await ExpectAsync(owner.GetAsync(Activities(api.Encode(data.DeletedModule.Id))), HttpStatusCode.NotFound);
        await ExpectAsync(Create(owner, csrf, api.Encode(data.DeletedModule.Id), request), HttpStatusCode.NotFound);
        await ExpectAsync(owner.GetAsync(Detail(api.Encode(data.SecondActivity.Id))), HttpStatusCode.NotFound);
        await ExpectAsync(Edit(owner, csrf, api.Encode(data.SecondActivity.Id), "Denied", ""), HttpStatusCode.NotFound);
        await ExpectAsync(Publish(owner, csrf, api.Encode(data.SecondActivity.Id), true), HttpStatusCode.NotFound);

        await using var db = await api.OpenDbAsync();
        const long collisionId = 9_876_543_210;
        db.CourseModules.Add(new CourseModule { Id = collisionId, CourseId = data.Course.Id, Title = "Colliding module", OrderIndex = 50 });
        var otherCourse = new Course { Title = "Other owner's course", InstructorId = data.OtherInstructor.Id };
        var otherModule = new CourseModule { Title = "Other owner's module" };
        otherModule.Activities.Add(new CourseActivity
        {
            Id = collisionId, Type = ActivityType.Lesson, Title = "Cross-owner target",
            Lesson = new Lesson { ContentMarkdown = "Original" }
        });
        otherCourse.Modules.Add(otherModule);
        db.Add(otherCourse);
        await db.SaveChangesAsync();
        await ExpectAsync(Edit(owner, csrf, api.Encode(collisionId), "Denied", ""), HttpStatusCode.NotFound);
        await ExpectAsync(Publish(owner, csrf, api.Encode(collisionId), true), HttpStatusCode.NotFound);
        Assert.Equal("Cross-owner target", (await ReadAsync<ManagedLessonResponse>(other.GetAsync(Detail(api.Encode(collisionId))))).Title);

        await db.Courses.Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(set => set.SetProperty(c => c.IsDeleted, true));
        await AssertDenied(owner, csrf, HttpStatusCode.NotFound, true);
    }

    [Fact]
    public async Task ConcurrentCreationAppendsAcrossTypesAndReplaysCurrentStateWithinModule()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var draftModule = api.Encode(data.DraftModule.Id);
        var first = new LessonCreateRequest("  Repeated title  ", "# Lesson\r\n\r\n**Text**", Guid.NewGuid());
        var distinct = first with { CreationOperationId = Guid.NewGuid() };

        await using var db = await api.OpenDbAsync();
        db.CourseActivities.AddRange(
            new CourseActivity { ModuleId = data.MainModule.Id, OrderIndex = 36, Title = "Draft problem", Type = ActivityType.Problem },
            new CourseActivity { ModuleId = data.MainModule.Id, OrderIndex = 95, Title = "Deleted", Type = ActivityType.Lesson, IsDeleted = true });
        await db.SaveChangesAsync();

        var miss = await Recover(owner, module, first.CreationOperationId!.Value);
        Assert.Null(miss.Lesson);
        var writes = await Task.WhenAll(
            ReadAsync<ManagedLessonResponse>(Create(owner, csrf, module, first)),
            ReadAsync<ManagedLessonResponse>(Create(owner, csrf, module, first with { Title = "Repeated title" })),
            ReadAsync<ManagedLessonResponse>(Create(owner, csrf, module, distinct)));
        Assert.Equal(writes[0], writes[1]);
        Assert.NotEqual(writes[0].Id, writes[2].Id);
        Assert.Equal(new[] { 37, 38 }, new[] { writes[0].OrderIndex, writes[2].OrderIndex }.Order());
        Assert.All(writes, saved =>
        {
            Assert.False(saved.IsPublished);
            Assert.Equal("Repeated title", saved.Title);
            Assert.Equal(module, saved.ModuleId);
            Assert.Equal(first.ContentMarkdown, saved.ContentMarkdown);
        });
        var operation = first.CreationOperationId.Value;
        Assert.Equal(writes[0], (await Recover(owner, module, operation)).Lesson);
        Assert.Null((await Recover(owner, draftModule, operation)).Lesson);
        var scoped = await ReadAsync<ManagedLessonResponse>(Create(owner, csrf, draftModule, first));
        Assert.NotEqual(writes[0].Id, scoped.Id);
        Assert.Equal(1, scoped.OrderIndex);
        Assert.Equal(scoped, (await Recover(owner, draftModule, operation)).Lesson);
        var empty = await ReadAsync<ManagedLessonResponse>(Create(owner, csrf, api.Encode(data.EmptyModule.Id), first));
        Assert.Equal(0, empty.OrderIndex);

        var target = writes[0].Id;
        await ReadAsync<ManagedLessonResponse>(Edit(owner, csrf, target, "Renamed", ""));
        var published = await ReadAsync<ManagedLessonResponse>(Publish(owner, csrf, target, true));
        Assert.True(published.IsPublished);
        Assert.Equal("", published.ContentMarkdown);
        Assert.Equal(published, (await Recover(owner, module, operation)).Lesson);
        Assert.Equal(published, await ReadAsync<ManagedLessonResponse>(Create(owner, csrf, module, first)));
        await ExpectAsync(Create(owner, csrf, module, first with { ContentMarkdown = "# Lesson\n\n**Text**" }), HttpStatusCode.Conflict);
        Assert.Equal(published, await ReadAsync<ManagedLessonResponse>(owner.GetAsync(Detail(target))));

        var activities = await db.CourseActivities.AsNoTracking().Where(a => a.ModuleId == data.MainModule.Id &&
            a.CreationOperationId != null).Include(a => a.Lesson).ToListAsync();
        Assert.Equal(2, activities.Count);
        Assert.All(activities, a => Assert.Equal(a.Id, a.Lesson!.ActivityId));
        var reserved = Assert.Single(activities, a => a.CreationOperationId == operation);
        Assert.Equal(LessonText.Normalize(first.Title, first.ContentMarkdown).Value!.CreationFingerprint(), reserved.CreationFingerprint);
        var unavailable = Assert.Single(activities, a => a.CreationOperationId == distinct.CreationOperationId);
        await db.Lessons.Where(l => l.ActivityId == unavailable.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.IsDeleted, true));
        await ExpectAsync(owner.GetAsync(Recovery(module, distinct.CreationOperationId!.Value)), HttpStatusCode.Conflict);
        await ExpectAsync(Create(owner, csrf, module, distinct), HttpStatusCode.Conflict);
        await db.CourseActivities.Where(a => a.Id == reserved.Id).ExecuteUpdateAsync(set => set.SetProperty(a => a.IsDeleted, true));
        await ExpectAsync(owner.GetAsync(Recovery(module, operation)), HttpStatusCode.Conflict);
        await ExpectAsync(Create(owner, csrf, module, first), HttpStatusCode.Conflict);
        Assert.Equal(2, await db.CourseActivities.IgnoreQueryFilters().CountAsync(a => a.ModuleId == data.MainModule.Id && a.CreationOperationId != null));
        db.CourseActivities.Add(new CourseActivity
        {
            ModuleId = data.MainModule.Id, Type = ActivityType.Lesson, OrderIndex = 101,
            Title = "Duplicate reservation", CreationOperationId = operation
        });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var violation = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, violation.SqlState);
        Assert.Equal("ix_course_activities_module_id_creation_operation_id", violation.ConstraintName);
    }

    [Fact]
    public async Task OwnerListAndStudentVisibilityFollowIndependentPublication()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var unenrolled = await data.LoginAsync(data.Unenrolled);
        var csrf = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var activity = api.Encode(data.FirstActivity.Id);
        var studentDetail = data.LessonUrl(data.FirstActivity);
        var studentList = data.ActivitiesUrl(data.MainModule);

        using (var response = await owner.GetAsync(Activities(module) + "?pageNumber=1&pageSize=1"))
        {
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl!.Private);
            Assert.True(response.Headers.CacheControl.NoStore);
            var list = (await response.Content.ReadFromJsonAsync<PaginatedResponse<InstructorActivityResponse>>())!;
            Assert.Equal(2, list.MaxCount);
            var row = Assert.Single(list.Data);
            Assert.Equal(ActivityType.Assessment, row.Type);
            Assert.False(row.IsPublished);
        }
        var second = await ReadAsync<PaginatedResponse<InstructorActivityResponse>>(owner.GetAsync(Activities(module) + "?pageNumber=2&pageSize=1"));
        Assert.Equal(activity, Assert.Single(second.Data).Id);

        await using var db = await api.OpenDbAsync();
        var progress = new ActivityProgress { ActivityId = data.FirstActivity.Id, UserId = data.Student.Id, IsCompleted = true };
        db.ActivityProgress.Add(progress);
        var submission = new AssignmentSubmission
        {
            Assignment = new Assignment
            {
                ActivityId = data.SecondActivity.Id, InstructionsMD = "Sibling assignment", SubmissionType = SubmissionType.Text
            },
            UserId = data.Student.Id, SubmissionText = "Preserved student answer", SubmittedOn = DateTime.UtcNow
        };
        db.AssignmentSubmissions.Add(submission);
        await db.SaveChangesAsync();
        Assert.False(data.Course.EnrollmentOpen);
        await ExpectAsync(student.GetAsync(studentDetail), HttpStatusCode.OK);
        await ExpectAsync(unenrolled.GetAsync(studentDetail), HttpStatusCode.NotFound);

        var unpublished = await ReadAsync<ManagedLessonResponse>(Publish(owner, csrf, activity, false));
        Assert.False(unpublished.IsPublished);
        Assert.Equal(unpublished, await ReadAsync<ManagedLessonResponse>(Publish(owner, csrf, activity, false)));
        await ExpectAsync(student.GetAsync(studentDetail), HttpStatusCode.NotFound);
        var siblings = await ReadAsync<PaginatedResponse<ActivityResponse>>(student.GetAsync(studentList));
        Assert.Equal(api.Encode(data.SecondActivity.Id), Assert.Single(siblings.Data).Id);

        await db.CourseModules.Where(m => m.Id == data.MainModule.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.IsPublished, false));
        await db.Courses.Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(set => set.SetProperty(c => c.IsPublished, false));
        var cleared = await ReadAsync<ManagedLessonResponse>(Edit(owner, csrf, activity, "Same lesson", ""));
        Assert.False(cleared.IsPublished);
        Assert.True((await ReadAsync<ManagedLessonResponse>(Publish(owner, csrf, activity, true))).IsPublished);
        await ExpectAsync(student.GetAsync(studentDetail), HttpStatusCode.NotFound);
        await db.Courses.Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(set => set.SetProperty(c => c.IsPublished, true));
        await ExpectAsync(student.GetAsync(studentDetail), HttpStatusCode.NotFound);
        await db.CourseModules.Where(m => m.Id == data.MainModule.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.IsPublished, true));
        var restored = await ReadAsync<LessonResponse>(student.GetAsync(studentDetail));
        Assert.Equal(activity, restored.ActivityInfo.Id);
        Assert.Equal("", restored.Info.ContentMarkdown);
        Assert.Equal(2, (await ReadAsync<PaginatedResponse<ActivityResponse>>(student.GetAsync(studentList))).MaxCount);
        Assert.True(await db.ActivityProgress.AnyAsync(p => p.Id == progress.Id && p.IsCompleted));
        await ExpectAsync(student.GetAsync($"/api/assignment/{api.Encode(data.SecondActivity.Id)}"), HttpStatusCode.OK);
        var storedSubmission = await db.AssignmentSubmissions.AsNoTracking().SingleAsync(s => s.Id == submission.Id);
        Assert.Equal(submission.SubmissionText, storedSubmission.SubmissionText);
        Assert.NotNull(storedSubmission.SubmittedOn);
        Assert.False(await db.RecentCourses.AnyAsync(r => r.CourseId == data.Course.Id));
        await db.Enrollments.Where(e => e.CourseId == data.Course.Id).ExecuteUpdateAsync(set => set.SetProperty(e => e.IsDeleted, true));
        await ExpectAsync(student.GetAsync(studentDetail), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MalformedInputAndSubtypeAssociationsAreContained()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var lesson = api.Encode(data.FirstActivity.Id);
        await ExpectAsync(owner.GetAsync(Activities(module) + "?pageSize=101"), HttpStatusCode.BadRequest);
        await ExpectAsync(owner.GetAsync(Recovery(module, Guid.Empty)), HttpStatusCode.BadRequest);
        await ExpectAsync(owner.GetAsync(Detail("!")), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, csrf, module, new("Lesson", "", Guid.Empty)), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, csrf, module, new("Lesson", null, Guid.NewGuid())), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, csrf, module, new("Lesson", new string('x', 100_001), Guid.NewGuid())), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, $"/api/lesson/{lesson}/set-publish", csrf, new { }), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, $"/api/lesson/{lesson}/set-publish", csrf, new { isPublished = "true" }), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, $"/api/lesson/{lesson}", csrf,
            new { title = "Wrong", contentMarkdown = "", orderIndex = 0 }), HttpStatusCode.BadRequest);

        await using var db = await api.OpenDbAsync();
        db.Lessons.Add(new Lesson { ActivityId = data.SecondActivity.Id, ContentMarkdown = "Wrong activity type" });
        var missing = new CourseActivity { ModuleId = data.MainModule.Id, Type = ActivityType.Lesson, Title = "Missing subtype", OrderIndex = 30 };
        var wrongReservation = new CourseActivity
        {
            ModuleId = data.MainModule.Id, Type = ActivityType.Assignment, Title = "Reserved by wrong type",
            OrderIndex = 31, CreationOperationId = Guid.NewGuid()
        };
        var mixed = new CourseActivity
        {
            ModuleId = data.MainModule.Id, Type = ActivityType.Lesson, Title = "Mixed subtypes", OrderIndex = 32,
            Lesson = new Lesson { ContentMarkdown = "Lesson subtype" },
            Assignment = new Assignment { SubmissionType = SubmissionType.Text, InstructionsMD = "Wrong additional subtype" }
        };
        db.CourseActivities.AddRange(missing, wrongReservation, mixed);
        await db.SaveChangesAsync();
        foreach (var id in new[] { missing.Id, data.SecondActivity.Id, wrongReservation.Id, mixed.Id })
        {
            await ExpectAsync(owner.GetAsync(Detail(api.Encode(id))), HttpStatusCode.NotFound);
            await ExpectAsync(Edit(owner, csrf, api.Encode(id), "Denied", "Denied"), HttpStatusCode.NotFound);
            await ExpectAsync(Publish(owner, csrf, api.Encode(id), true), HttpStatusCode.NotFound);
        }
        await ExpectAsync(Create(owner, csrf, module, new("Lesson", "", wrongReservation.CreationOperationId)), HttpStatusCode.Conflict);
        await ExpectAsync(owner.GetAsync(Recovery(module, wrongReservation.CreationOperationId!.Value)), HttpStatusCode.Conflict);
        await db.Lessons.Where(l => l.ActivityId == data.FirstActivity.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.IsDeleted, true));
        await ExpectAsync(Edit(owner, csrf, lesson, "Denied", "Denied"), HttpStatusCode.NotFound);
        await ExpectAsync(Publish(owner, csrf, lesson, false), HttpStatusCode.NotFound);
        db.CourseActivities.Add(new CourseActivity
        {
            ModuleId = data.MainModule.Id, Type = ActivityType.Assessment, Title = "Exhausted", OrderIndex = int.MaxValue
        });
        await db.SaveChangesAsync();
        await ExpectAsync(Create(owner, csrf, module, new("Lesson", "", Guid.NewGuid())), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task FailedSubtypeWritesRollBackAndConcurrentEditsCommitCompletePairs()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var activity = api.Encode(data.FirstActivity.Id);
        await using var db = await api.OpenDbAsync();
        var original = await ReadAsync<ManagedLessonResponse>(owner.GetAsync(Detail(activity)));
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE lessons ADD CONSTRAINT lesson_it_forced_failure
            CHECK (content_markdown <> 'lesson-it-forced-subtype-failure') NOT VALID
            """);
        try
        {
            const string badMarkdown = "lesson-it-forced-subtype-failure";
            var request = new LessonCreateRequest("No orphan", badMarkdown, Guid.NewGuid());
            await ExpectAsync(Create(owner, csrf, module, request), HttpStatusCode.InternalServerError);
            Assert.Null((await Recover(owner, module, request.CreationOperationId!.Value)).Lesson);
            Assert.False(await db.CourseActivities.IgnoreQueryFilters().AnyAsync(a => a.ModuleId == data.MainModule.Id && a.Title == "No orphan"));
            Assert.False(await db.Lessons.IgnoreQueryFilters().AnyAsync(l => l.ContentMarkdown == badMarkdown));
            await ExpectAsync(Edit(owner, csrf, activity, "Must roll back", badMarkdown), HttpStatusCode.InternalServerError);
            Assert.Equal(original, await ReadAsync<ManagedLessonResponse>(owner.GetAsync(Detail(activity))));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE lessons DROP CONSTRAINT lesson_it_forced_failure");
        }

        var firstEdit = ReadAsync<ManagedLessonResponse>(Edit(owner, csrf, activity, original.Title, "Body A"));
        var secondEdit = ReadAsync<ManagedLessonResponse>(Edit(owner, csrf, activity, "Title B", "Body B"));
        var publication = ReadAsync<ManagedLessonResponse>(Publish(owner, csrf, activity, false));
        var writes = await Task.WhenAll(firstEdit, secondEdit, publication);
        Assert.Equal((original.Title, "Body A"), (writes[0].Title, writes[0].ContentMarkdown));
        Assert.Equal(("Title B", "Body B"), (writes[1].Title, writes[1].ContentMarkdown));
        var persisted = await ReadAsync<ManagedLessonResponse>(owner.GetAsync(Detail(activity)));
        Assert.Contains((persisted.Title, persisted.ContentMarkdown), new[] { (original.Title, "Body A"), ("Title B", "Body B") });
        Assert.Equal(original.OrderIndex, persisted.OrderIndex);
        Assert.False(persisted.IsPublished);
    }

    private static string Activities(string moduleId) => $"/api/module/instructor/{moduleId}/activities";
    private static string Detail(string id) => $"/api/lesson/instructor/{id}";
    private static string Recovery(string moduleId, Guid operation) => $"/api/module/instructor/{moduleId}/lesson-creations/{operation}";
    private static Task<LessonCreationRecoveryResponse> Recover(HttpClient client, string moduleId, Guid operation) =>
        ReadAsync<LessonCreationRecoveryResponse>(client.GetAsync(Recovery(moduleId, operation)));
    private static Task<HttpResponseMessage> Create(HttpClient client, string? csrf, string moduleId, LessonCreateRequest request) =>
        JsonAsync(client, HttpMethod.Post, $"/api/lesson/{moduleId}", csrf, request);
    private static Task<HttpResponseMessage> Edit(HttpClient client, string? csrf, string id, string title, string markdown) =>
        JsonAsync(client, HttpMethod.Put, $"/api/lesson/{id}", csrf, new LessonEditRequest(title, markdown));
    private static Task<HttpResponseMessage> Publish(HttpClient client, string? csrf, string id, bool published) =>
        JsonAsync(client, HttpMethod.Post, $"/api/lesson/{id}/set-publish", csrf, new LessonPublicationRequest(published));
}
