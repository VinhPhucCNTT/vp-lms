using System.Net;
using System.Net.Http.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Learning;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class LessonReadTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task EnrolledStudentCanReadMarkdownUsingTheListedIdWhenEnrollmentIsClosed()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var student = await data.LoginAsync(data.Student);
        Assert.False(data.Course.EnrollmentOpen);

        var activities = await student.GetFromJsonAsync<PaginatedResponse<ActivityResponse>>(data.ActivitiesUrl(data.MainModule));
        Assert.NotNull(activities);
        var activity = Assert.Single(activities.Data, a => a.Type == ActivityType.Lesson);
        Assert.Equal(api.Encode(data.FirstActivity.Id), activity.Id);

        var lesson = await student.GetFromJsonAsync<LessonResponse>($"/api/lesson/{activity.Id}");
        Assert.NotNull(lesson);
        Assert.Equal(activity.Id, lesson.ActivityInfo.Id);
        Assert.Equal(activity.Title, lesson.ActivityInfo.Title);
        Assert.Equal(activity.Type, lesson.ActivityInfo.Type);
        Assert.Equal(activity.OrderIndex, lesson.ActivityInfo.OrderIndex);
        Assert.Equal(WorkspaceData.LessonMarkdown, lesson.Info.ContentMarkdown);
    }

    [Fact]
    public async Task DirectLessonReadsRequireAuthenticationAndCurrentCourseAccess()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var anonymous = api.CreateClient();
        using var unenrolled = await data.LoginAsync(data.Unenrolled);
        using var otherInstructor = await data.LoginAsync(data.OtherInstructor);
        using var student = await data.LoginAsync(data.Student);
        var url = data.LessonUrl(data.FirstActivity);

        await AssertStatus(anonymous, url, HttpStatusCode.Unauthorized);
        await AssertStatus(unenrolled, url, HttpStatusCode.NotFound);
        await AssertStatus(otherInstructor, url, HttpStatusCode.NotFound);
        await AssertStatus(student, "/api/lesson/!", HttpStatusCode.BadRequest);
        await AssertStatus(student, url, HttpStatusCode.OK);

        await using var db = await api.OpenDbAsync();
        db.Enrollments.Remove(await db.Enrollments.SingleAsync(e => e.CourseId == data.Course.Id));
        await db.SaveChangesAsync();
        await AssertStatus(student, url, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("course", false)]
    [InlineData("course", true)]
    [InlineData("module", false)]
    [InlineData("module", true)]
    [InlineData("activity", false)]
    [InlineData("activity", true)]
    public async Task DraftsAreOwnerOnlyAndDeletedAncestorsAreHiddenFromEveryone(string level, bool deleted)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var student = await data.LoginAsync(data.Student);
        using var owner = await data.LoginAsync(data.Owner);
        await using (var db = await api.OpenDbAsync())
        {
            // Keep deleted rows published to verify deletion independently of publication.
            switch (level)
            {
                case "course":
                    var course = await db.Courses.SingleAsync(c => c.Id == data.Course.Id);
                    course.IsDeleted = deleted;
                    course.IsPublished = deleted;
                    break;
                case "module":
                    var module = await db.CourseModules.SingleAsync(m => m.Id == data.MainModule.Id);
                    module.IsDeleted = deleted;
                    module.IsPublished = deleted;
                    break;
                case "activity":
                    var activity = await db.CourseActivities.SingleAsync(a => a.Id == data.FirstActivity.Id);
                    activity.IsDeleted = deleted;
                    activity.IsPublished = deleted;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(level));
            }
            await db.SaveChangesAsync();
        }

        var url = data.LessonUrl(data.FirstActivity);
        await AssertStatus(student, url, HttpStatusCode.NotFound);
        await AssertStatus(owner, url, deleted ? HttpStatusCode.NotFound : HttpStatusCode.OK);
    }

    [Fact]
    public async Task EmptyMarkdownIsReadableButDeletedMissingAndWrongTypeLessonsAreUnavailable()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var student = await data.LoginAsync(data.Student);
        using var owner = await data.LoginAsync(data.Owner);
        await using var db = await api.OpenDbAsync();
        var lesson = await db.Lessons.SingleAsync(l => l.ActivityId == data.FirstActivity.Id);
        lesson.ContentMarkdown = " \n";
        db.Lessons.Add(new Lesson { ActivityId = data.SecondActivity.Id, ContentMarkdown = "Wrong activity type" });
        var missing = new CourseActivity
        {
            ModuleId = data.MainModule.Id, Type = ActivityType.Lesson, IsPublished = true,
            Title = "Lesson without a body", OrderIndex = 30
        };
        db.CourseActivities.Add(missing);
        await db.SaveChangesAsync();

        var url = data.LessonUrl(data.FirstActivity);
        var response = await student.GetFromJsonAsync<LessonResponse>(url);
        Assert.NotNull(response);
        Assert.Equal(" \n", response.Info.ContentMarkdown);

        db.Lessons.Remove(lesson);
        await db.SaveChangesAsync();
        foreach (var client in new[] { student, owner })
        {
            await AssertStatus(client, url, HttpStatusCode.NotFound);
            await AssertStatus(client, data.LessonUrl(missing), HttpStatusCode.NotFound);
            await AssertStatus(client, data.LessonUrl(data.SecondActivity), HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task LessonReadsDoNotCreateOrUpdateProgressOrRecentAccess()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var student = await data.LoginAsync(data.Student);
        using var unenrolled = await data.LoginAsync(data.Unenrolled);
        var url = data.LessonUrl(data.FirstActivity);
        await using var db = await api.OpenDbAsync();
        var recent = db.RecentCourses.Where(r => r.CourseId == data.Course.Id);
        var progress = db.ActivityProgress.Where(p => p.ActivityId == data.FirstActivity.Id);

        await AssertStatus(student, url, HttpStatusCode.OK);
        Assert.Empty(await recent.ToListAsync());
        Assert.Empty(await progress.ToListAsync());

        var timestamp = DateTime.UnixEpoch;
        db.RecentCourses.Add(new RecentCourse
        {
            CourseId = data.Course.Id, UserId = data.Student.Id, LastAccessedAt = timestamp
        });
        db.ActivityProgress.Add(new ActivityProgress
        {
            ActivityId = data.FirstActivity.Id, UserId = data.Student.Id, LastAccessedAt = timestamp
        });
        await db.SaveChangesAsync();

        await AssertStatus(student, url, HttpStatusCode.OK);
        await AssertStatus(unenrolled, url, HttpStatusCode.NotFound);
        Assert.Equal(timestamp, (await recent.AsNoTracking().SingleAsync()).LastAccessedAt);
        var savedProgress = await progress.AsNoTracking().SingleAsync();
        Assert.Equal(timestamp, savedProgress.LastAccessedAt);
        Assert.False(savedProgress.IsCompleted);
        Assert.Null(savedProgress.CompletedAt);
    }

    private static async Task AssertStatus(HttpClient client, string url, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(expected, response.StatusCode);
    }
}
