using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Content;
using Backend.Api.Services.Development;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assignments;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Entities.Users;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class LessonMigrationTests
{
    private const string PreviousMigration = "20261209075051_ModuleCreationIdentity";
    private const string BeforeAttachments = "20261214184042_CodingProblemAvailability";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreshAndPopulatedUpgradePreserveRowsAndSupportRepeatSeeding(bool upgrade)
    {
        var guarded = TestDatabase.Parse(Environment.GetEnvironmentVariable(TestDatabase.Variable));
        await TestDatabase.VerifyServerAsync(guarded);
        await using var connection = new NpgsqlConnection(guarded.ConnectionString);
        await connection.OpenAsync();
        var schema = $"lesson_migration_{Guid.NewGuid():N}";
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection);
        await create.ExecuteNonQueryAsync();
        try
        {
            var isolated = new NpgsqlConnectionStringBuilder(guarded.ConnectionString) { SearchPath = schema, Pooling = false };
            await using var services = new ServiceCollection().AddDbContextFactory<AppDbContext>(options =>
                options.UseNpgsql(isolated.ConnectionString).UseSnakeCaseNamingConvention()).BuildServiceProvider();
            await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();

            long? existingAssignmentFileId = null;
            if (upgrade)
            {
                await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
                await AddLegacyWelcomeRowsAsync(db);
                Assert.Empty(await db.Database.SqlQueryRaw<int>("""
                    SELECT order_index AS "Value" FROM course_activities
                    WHERE is_deleted = false GROUP BY module_id, order_index HAVING count(*) > 1
                    """).ToListAsync());
                await db.GetService<IMigrator>().MigrateAsync(BeforeAttachments);
                var assignment = new Assignment
                {
                    ActivityId = 100, InstructionsMD = "Existing assignment", SubmissionType = SubmissionType.File
                };
                var submission = new AssignmentSubmission { Assignment = assignment, UserId = 10, SubmittedOn = DateTime.UtcNow };
                var assignmentFile = new AssignmentFile
                {
                    Submission = submission,
                    File = new FileAsset
                    {
                        UserId = 10, StoragePath = "submissions/legacy.txt", OriginalFileName = "legacy.txt",
                        ContentType = "text/plain", SizeInBytes = 42
                    }
                };
                db.AssignmentFiles.Add(assignmentFile);
                await db.SaveChangesAsync();
                existingAssignmentFileId = assignmentFile.Id;
                db.ChangeTracker.Clear();
            }

            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
            var indexes = await db.Database.SqlQueryRaw<string>("""
                SELECT indexdef AS "Value" FROM pg_indexes
                WHERE schemaname = current_schema() AND tablename = 'course_activities'
                """).ToListAsync();
            Assert.Contains(indexes, index => index.Contains("CREATE UNIQUE INDEX") &&
                index.Contains("(module_id, order_index)") && index.Contains("WHERE (is_deleted = false)"));
            Assert.Contains(indexes, index => index.Contains("CREATE UNIQUE INDEX") &&
                index.Contains("(module_id, creation_operation_id)") && index.EndsWith("WHERE (creation_operation_id IS NOT NULL)"));
            var attachmentIndexes = await db.Database.SqlQueryRaw<string>("""
                SELECT indexdef AS "Value" FROM pg_indexes
                WHERE schemaname = current_schema() AND tablename = 'lesson_attachments'
                """).ToListAsync();
            Assert.Contains(attachmentIndexes, index => index.StartsWith("CREATE UNIQUE INDEX") &&
                index.EndsWith("(file_asset_id)"));
            Assert.Contains(attachmentIndexes, index => index.StartsWith("CREATE UNIQUE INDEX") &&
                index.EndsWith("(lesson_id, upload_operation_id)"));
            Assert.Empty(await db.LessonAttachments.IgnoreQueryFilters().ToListAsync());

            if (upgrade)
            {
                await AssertLegacyRowsAsync(db);
                var file = await db.AssignmentFiles.AsNoTracking().Include(f => f.File)
                    .Include(f => f.Submission.Assignment).SingleAsync(f => f.Id == existingAssignmentFileId);
                Assert.Equal("Existing assignment", file.Submission.Assignment.InstructionsMD);
                Assert.NotNull(file.Submission.SubmittedOn);
                Assert.Equal("submissions/legacy.txt", file.File.StoragePath);
                Assert.Equal(42, file.File.SizeInBytes);
            }

            var workingDirectory = Directory.GetCurrentDirectory();
            try
            {
                Directory.SetCurrentDirectory(FindApiSource());
                if (!upgrade)
                {
                    db.Courses.Add(new Course
                    {
                        Title = "Test course 1",
                        Description = "Another owner's course",
                        Instructor = new User
                        {
                            Email = "lesson-migration-other-owner@example.test", FirstName = "Other",
                            LastName = "Owner", PasswordHash = "unused", Role = UserRoles.Instructor
                        }
                    });
                    await db.SaveChangesAsync();
                }
                await DevelopmentDataSeeder.SeedAsync(services);
                var seeded = await db.CourseActivities.IgnoreQueryFilters().OrderBy(a => a.Id).Select(a =>
                    new { a.Id, a.ModuleId, a.Title, a.Type, a.OrderIndex, a.IsPublished, a.IsDeleted }).ToListAsync();
                Assert.NotEmpty(seeded);
                Assert.Contains(seeded, a => a.Title == "Add Two Numbers");
                if (!upgrade)
                {
                    Assert.Contains(seeded, a => a.Title == "Welcome Lesson" && a.OrderIndex == 0);
                    Assert.Contains(seeded, a => a.Title == "Welcome Quiz" && a.OrderIndex == 1);
                    Assert.Contains(seeded, a => a.Title == "Welcome Assignment" && a.OrderIndex == 2);
                }
                else
                {
                    Assert.DoesNotContain(seeded, a => a.ModuleId == 10 &&
                        (a.Title == "Welcome Lesson" || a.Title == "Welcome Quiz" || a.Title == "Welcome Assignment"));
                    await AssertLegacyRowsAsync(db);
                }
                await DevelopmentDataSeeder.SeedAsync(services);
                Assert.Equal(seeded, await db.CourseActivities.IgnoreQueryFilters().OrderBy(a => a.Id).Select(a =>
                    new { a.Id, a.ModuleId, a.Title, a.Type, a.OrderIndex, a.IsPublished, a.IsDeleted }).ToListAsync());
                if (upgrade)
                    await AssertLegacyRowsAsync(db);
                else
                    await AssertWelcomeQuizPreservedAsync(db, services);
                await AssertProgrammingAssessmentsPreservedAsync(db, services, removePassword: upgrade);
                await AssertCodingFixturePreservedAsync(db, services);
                if (!upgrade)
                    await AssertDepartmentStateSurvivesSeedingAsync(db, services);
            }
            finally
            {
                Directory.SetCurrentDirectory(workingDirectory);
            }
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task AssertDepartmentStateSurvivesSeedingAsync(AppDbContext db, IServiceProvider services)
    {
        var owner = await db.Users.SingleAsync(row => row.Email == DevelopmentDataSeeder.InstructorEmail);
        var fixture = await db.Courses.SingleAsync(c => c.InstructorId == owner.Id && c.Title == "Test course 1");
        var sample = await db.Courses.SingleAsync(c => c.InstructorId == owner.Id && c.Title == "Data Structures and Algorithms");
        var retained = await db.Courses.SingleAsync(c => c.InstructorId == owner.Id && c.Title == "Test course 3");
        Assert.Empty(await db.Departments.ToListAsync());
        Assert.Null(fixture.DepartmentId);
        Assert.Null(sample.DepartmentId);
        var old = new Department { Name = "Department A" };
        var next = new Department { Name = "Department B" };
        var unused = new Department { Name = "Department C" };
        db.Departments.AddRange(old, next, unused);
        fixture.Department = old;
        sample.Department = old;
        retained.Department = old;
        retained.IsDeleted = true;
        await db.SaveChangesAsync();

        fixture.Department = next;
        sample.Department = null;
        next.Name = "Renamed sample department";
        db.Departments.Remove(unused);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await DevelopmentDataSeeder.SeedAsync(services);
        await DevelopmentDataSeeder.SeedAsync(services);
        Assert.Equal(new[] { "Department A", "Renamed sample department" },
            await db.Departments.OrderBy(department => department.Id).Select(department => department.Name).ToArrayAsync());
        Assert.Equal(next.Id, await db.Courses.Where(c => c.Id == fixture.Id).Select(c => c.DepartmentId).SingleAsync());
        Assert.Null(await db.Courses.Where(c => c.Id == sample.Id).Select(c => c.DepartmentId).SingleAsync());
        Assert.Equal(old.Id, await db.Courses.IgnoreQueryFilters().Where(c => c.Id == retained.Id && c.IsDeleted)
            .Select(c => c.DepartmentId).SingleAsync());
        Assert.False(await db.Courses.AnyAsync(c => c.InstructorId == owner.Id && c.Title == retained.Title));
        var other = await db.Courses.SingleAsync(c => c.Title == fixture.Title && c.InstructorId != owner.Id);
        Assert.Equal("Another owner's course", other.Description);
        Assert.False(other.IsPublished);
        Assert.Null(other.DepartmentId);
    }
    private static async Task AssertCodingFixturePreservedAsync(AppDbContext db, IServiceProvider services)
    {
        var problem = await db.CodingProblems.SingleAsync(row => row.Activity.Title == "Add Two Numbers");
        var profile = await db.CompilerProfiles.Where(TrustedCompilerProfiles.Eligible)
            .SingleAsync(row => row.ProblemId == problem.Id);
        var cases = await db.ProblemTestCases.Where(row => row.ProblemId == problem.Id).OrderBy(row => row.OrderIndex).ToArrayAsync();
        Assert.Equal(2, cases.Length);
        Assert.True(cases[0].IsVisible);
        Assert.False(cases[1].IsVisible);
        cases[0].OrderIndex = 4;
        cases[0].Input = "edited";
        cases[0].IsVisible = false;
        db.ProblemTestCases.Remove(cases[1]);
        var student = await db.Users.SingleAsync(row => row.Email == "dev.student@vp-lms.local");
        db.ProblemSubmissions.Add(new()
        {
            ProblemId = problem.Id, UserId = student.Id, ProfileId = profile.Id,
            SubmittedCode = "print(0)", Status = SubmissionStatus.SystemError, IsDeleted = true
        });
        await db.SaveChangesAsync();
        await DevelopmentDataSeeder.SeedAsync(services);
        var retained = Assert.Single(await db.ProblemTestCases.AsNoTracking().Where(row => row.ProblemId == problem.Id).ToListAsync());
        Assert.Equal(cases[0].Id, retained.Id);
        Assert.Equal((4, "edited", false), (retained.OrderIndex, retained.Input, retained.IsVisible));
        Assert.Equal(profile.Id, await db.CompilerProfiles.Where(TrustedCompilerProfiles.Eligible)
            .Where(row => row.ProblemId == problem.Id).Select(row => row.Id).SingleAsync());

        var activity = await db.CourseActivities.SingleAsync(row => row.Id == problem.ActivityId);
        activity.Title = "Renamed coding fixture";
        var last = await db.CourseActivities.Where(row => row.ModuleId == activity.ModuleId).MaxAsync(row => row.OrderIndex);
        var authored = new CodingProblem
        {
            Activity = new()
            {
                ModuleId = activity.ModuleId, Type = ActivityType.Problem, Title = "Add Two Numbers",
                CreationOperationId = Guid.NewGuid(), OrderIndex = last + 1
            },
            FunctionSignature = "", ProblemStatementMarkdown = "Instructor Markdown"
        };
        db.CodingProblems.Add(authored);
        await db.SaveChangesAsync();
        await DevelopmentDataSeeder.SeedAsync(services);
        Assert.Empty(await db.ProblemTestCases.IgnoreQueryFilters().Where(row => row.ProblemId == authored.Id).ToListAsync());
        Assert.Empty(await db.CompilerProfiles.IgnoreQueryFilters().Where(row => row.ProblemId == authored.Id).ToListAsync());

        var compiler = await db.Compilers.SingleAsync(row => row.Id == profile.CompilerId);
        compiler.Version = "conflicting definition";
        await db.SaveChangesAsync();
        Assert.Null(await ApprovedCompilerProfile.ProvisionAsync(db, CancellationToken.None));
        Assert.Equal("conflicting definition", await db.Compilers.AsNoTracking().Where(row => row.Id == compiler.Id)
            .Select(row => row.Version).SingleAsync());
    }

    private static async Task AssertProgrammingAssessmentsPreservedAsync(AppDbContext db, IServiceProvider services, bool removePassword)
    {
        const string originalTitle = "Password-Protected Programming Check";
        var module = await db.CourseModules.SingleAsync(m => m.Title == "Getting Started with Programming");
        var fixtures = db.Assessments.Where(a => a.Activity.ModuleId == module.Id);
        var originalIds = await fixtures.OrderBy(a => a.Id).Select(a => a.Id).ToArrayAsync();
        Assert.Equal(8, originalIds.Length);
        Assert.Equal(8, await db.CourseActivities.CountAsync(a => a.ModuleId == module.Id && a.Type == ActivityType.Assessment));
        var assessment = await fixtures.Include(a => a.Activity).Include(a => a.Questions).SingleAsync(a => a.Activity.Title == originalTitle);
        Assert.NotNull(assessment.AccessPasswordHash);
        var student = await db.Users.SingleAsync(u => u.Email == DevelopmentDataSeeder.StudentEmail);
        var firstQuestion = assessment.Questions.OrderBy(q => q.OrderIndex).First();
        var attempt = new AssessmentAttempt
        {
            AssessmentId = assessment.Id, StudentId = student.Id, AttemptNumber = 1, Status = AssessmentAttemptStatus.InProgress,
            Questions = [new AttemptQuestion { AssessmentQuestionId = firstQuestion.Id, Points = firstQuestion.Points, OrderIndex = firstQuestion.OrderIndex }]
        };
        assessment.Activity.Title = "Renamed fixture";
        assessment.Activity.IsPublished = false;
        assessment.TimeLimitMinutes = 25;
        assessment.MaxAttempts = 7;
        assessment.ShowResults = false;
        assessment.AccessPasswordHash = removePassword ? null : AssessmentPassword.Hash("disposable replacement fixture");
        firstQuestion.Text = "Edited fixture prompt";
        db.AssessmentAttempts.Add(attempt);
        await db.SaveChangesAsync();
        var expected = await fixtures.AsNoTracking().Where(a => a.Id == assessment.Id).Select(a => new
        {
            a.ActivityId, a.Activity.Title, a.Activity.UpdatedAt, a.Activity.IsPublished,
            a.TimeLimitMinutes, a.MaxAttempts, a.ShowResults, a.AccessPasswordHash, a.AvailableUntil
        }).SingleAsync();
        var questions = await db.AssessmentQuestions.AsNoTracking().Where(q => q.AssessmentId == assessment.Id)
            .OrderBy(q => q.OrderIndex).ToListAsync();

        await DevelopmentDataSeeder.SeedAsync(services);
        Assert.Equal(originalIds, await fixtures.OrderBy(a => a.Id).Select(a => a.Id).ToArrayAsync());
        Assert.False(await db.CourseActivities.AnyAsync(a => a.ModuleId == module.Id && a.Title == originalTitle));
        Assert.Equal(expected, await fixtures.AsNoTracking().Where(a => a.Id == assessment.Id).Select(a => new
        {
            a.ActivityId, a.Activity.Title, a.Activity.UpdatedAt, a.Activity.IsPublished,
            a.TimeLimitMinutes, a.MaxAttempts, a.ShowResults, a.AccessPasswordHash, a.AvailableUntil
        }).SingleAsync());
        var retained = await db.AssessmentQuestions.AsNoTracking().Where(q => q.AssessmentId == assessment.Id)
            .OrderBy(q => q.OrderIndex).ToListAsync();
        Assert.Equal(questions.Select(q => (q.Id, q.Text, q.Points, q.UpdatedAt, q.QuestionData.RootElement.GetRawText())),
            retained.Select(q => (q.Id, q.Text, q.Points, q.UpdatedAt, q.QuestionData.RootElement.GetRawText())));
        var captured = await db.AttemptQuestions.SingleAsync(q => q.AttemptId == attempt.Id);
        Assert.Equal(firstQuestion.Id, captured.AssessmentQuestionId);
        Assert.Equal(firstQuestion.Points, captured.Points);
    }

    private static async Task AssertWelcomeQuizPreservedAsync(AppDbContext db, IServiceProvider services)
    {
        var quiz = await db.Assessments.SingleAsync(a => a.Activity.Title == "Welcome Quiz");
        var question = await db.AssessmentQuestions.SingleAsync(q => q.AssessmentId == quiz.Id);
        var plan = QuestionSelectionService.Validate(quiz.Id, [question], []).Value!;
        Assert.Equal(1, plan.QuestionCount);
        Assert.NotNull(ParticipationQuestion.Read(question.QuestionType, question.QuestionData));

        question.Text = "Fixture prompt intentionally edited";
        await db.SaveChangesAsync();
        await DevelopmentDataSeeder.SeedAsync(services);
        await db.Entry(question).ReloadAsync();
        Assert.Equal("Fixture prompt intentionally edited", question.Text);

        var student = await db.Users.SingleAsync(user => user.Email == DevelopmentDataSeeder.StudentEmail);
        var attempt = new AssessmentAttempt
        {
            AssessmentId = quiz.Id, StudentId = student.Id, AttemptNumber = 1, Status = AssessmentAttemptStatus.InProgress,
            Questions = [new AttemptQuestion { AssessmentQuestionId = question.Id, Points = question.Points, OrderIndex = question.OrderIndex }]
        };
        db.AssessmentAttempts.Add(attempt);
        await db.SaveChangesAsync();
        await DevelopmentDataSeeder.SeedAsync(services);
        var frozen = await db.AssessmentQuestions.AsNoTracking().SingleAsync(q => q.AssessmentId == quiz.Id);
        Assert.Equal(question.Id, frozen.Id);
        Assert.Equal(question.Text, frozen.Text);
        Assert.Equal(question.QuestionData.RootElement.GetRawText(), frozen.QuestionData.RootElement.GetRawText());
        Assert.Equal(question.UpdatedAt, frozen.UpdatedAt);

        // Model a retained row left by an earlier version, even though the authoring API now rejects this edit.
        question.IsDeleted = true;
        question.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await DevelopmentDataSeeder.SeedAsync(services);
        Assert.Empty(await db.AssessmentQuestions.Where(q => q.AssessmentId == quiz.Id).ToListAsync());
        var retained = await db.AssessmentQuestions.IgnoreQueryFilters().AsNoTracking().SingleAsync(q => q.AssessmentId == quiz.Id);
        Assert.Equal(question.Id, retained.Id);
        Assert.Equal(question.Text, retained.Text);
        Assert.True(retained.IsDeleted);
        Assert.Equal(attempt.Id, await db.AssessmentAttempts.Where(a => a.AssessmentId == quiz.Id).Select(a => a.Id).SingleAsync());
        Assert.Equal(question.Id, await db.AttemptQuestions.Where(q => q.AttemptId == attempt.Id).Select(q => q.AssessmentQuestionId).SingleAsync());
    }

    private static string FindApiSource()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var api = Path.Combine(directory.FullName, "Backend.Api");
            if (File.Exists(Path.Combine(api, "markdown-sample-data.md")))
                return api;
        }
        throw new InvalidOperationException("Could not locate the development Markdown seed.");
    }

    private static Task AddLegacyWelcomeRowsAsync(AppDbContext db) => db.Database.ExecuteSqlRawAsync("""
        INSERT INTO users (id, email, password_hash, first_name, last_name, is_active, role, is_deleted, created_at, updated_at)
        VALUES (10, 'dev.instructor@vp-lms.local', 'fixture-only', 'Existing', 'Instructor', true, 'Instructor', false, now(), now());

        INSERT INTO courses (id, instructor_id, title, is_published, enrollment_open, is_deleted, created_at, updated_at)
        VALUES (10, 10, 'Introduction to VP-LMS', true, false, false, now(), now());

        INSERT INTO modules (id, course_id, title, order_index, is_published, is_deleted, created_at, updated_at)
        VALUES (10, 10, 'Existing welcome module', 0, true, false, now(), now());

        INSERT INTO course_activities (id, module_id, type, title, order_index, is_published, is_deleted, created_at, updated_at)
        VALUES (100, 10, 'Assignment', 'Existing assignment', 0, true, false, now(), now()),
               (101, 10, 'Lesson', 'Existing draft', 1, false, false, now(), now()),
               (102, 10, 'Problem', 'Existing problem', 2, true, false, now(), now()),
               (107, 10, 'Lesson', 'Existing deleted lesson', 1, true, true, now(), now());
        INSERT INTO lessons (id, activity_id, content_markdown, is_deleted, created_at, updated_at)
        VALUES (100, 101, E'# Legacy draft\r\n\r\nBody', false, now(), now());

        INSERT INTO problems (activity_id, problem_statement_markdown, function_signature, time_limit_ms, memory_limit_mb,
            is_practice, difficulty, is_deleted, created_at, updated_at)
        VALUES (102, 'Existing statement', 'stdin/stdout', 1000, 128, false, 1, false, now(), now());

        SELECT setval(pg_get_serial_sequence('users', 'id'), 10), setval(pg_get_serial_sequence('courses', 'id'), 10),
               setval(pg_get_serial_sequence('modules', 'id'), 10), setval(pg_get_serial_sequence('course_activities', 'id'), 107),
               setval(pg_get_serial_sequence('lessons', 'id'), 100);
        """);

    private static async Task AssertLegacyRowsAsync(AppDbContext db)
    {
        var activities = await db.CourseActivities.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Id >= 100 && a.Id <= 107).OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(new long[] { 100, 101, 102, 107 }, activities.Select(a => a.Id));
        Assert.Equal(new[] { 0, 1, 2, 1 }, activities.Select(a => a.OrderIndex));
        Assert.Equal(new[] { ActivityType.Assignment, ActivityType.Lesson, ActivityType.Problem, ActivityType.Lesson },
            activities.Select(a => a.Type));
        Assert.All(activities, a =>
        {
            Assert.Equal(10, a.ModuleId);
            Assert.Null(a.CreationOperationId);
            Assert.Null(a.CreationFingerprint);
        });
        Assert.False(activities[1].IsPublished);
        Assert.True(activities[3].IsDeleted);
        var stored = await db.Lessons.AsNoTracking().SingleAsync(l => l.Id == 100);
        Assert.Equal(101, stored.ActivityId);
        Assert.Equal("# Legacy draft\r\n\r\nBody", stored.ContentMarkdown);
        var problem = await db.CodingProblems.AsNoTracking().SingleAsync(row => row.ActivityId == 102);
        Assert.Equal("Existing statement", problem.ProblemStatementMarkdown);
        Assert.Null(problem.AvailableFrom);
        Assert.Null(problem.AvailableUntil);
    }
}
