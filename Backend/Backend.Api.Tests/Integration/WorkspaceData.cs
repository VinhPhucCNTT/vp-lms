using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

internal sealed class WorkspaceData(WorkspaceApiFactory api) : IAsyncDisposable
{
    internal const string LessonMarkdown = "# Lesson heading\n\nRead **this** first.";
    internal const string Password = "Workspace-test-login-only!";
    private readonly string marker = $"workspace-it-{Guid.NewGuid():N}";
    private readonly List<long> userIds = [];
    private readonly List<long> courseIds = [];
    private readonly List<long> fileIds = [];

    internal User Owner { get; private set; } = null!;
    internal User Student { get; private set; } = null!;
    internal User Unenrolled { get; private set; } = null!;
    internal User OtherInstructor { get; private set; } = null!;
    internal Course Course { get; private set; } = null!;
    internal CourseModule MainModule { get; private set; } = null!;
    internal CourseModule EmptyModule { get; private set; } = null!;
    internal CourseModule DraftModule { get; private set; } = null!;
    internal CourseModule DeletedModule { get; private set; } = null!;
    internal CourseActivity FirstActivity { get; private set; } = null!;
    internal CourseActivity SecondActivity { get; private set; } = null!;
    internal string CourseUrl => $"/api/course/{api.Encode(Course.Id)}";
    internal string ModulesUrl => $"{CourseUrl}/modules";
    internal string ActivitiesUrl(CourseModule module) => $"/api/module/{api.Encode(module.Id)}/activities";
    internal string LessonUrl(CourseActivity activity) => $"/api/lesson/{api.Encode(activity.Id)}";

    internal async Task SeedAsync()
    {
        await using var db = await api.OpenDbAsync();
        var hash = Argon2.Hash(Password);
        Owner = MakeUser("Owner", UserRoles.Instructor, hash);
        Student = MakeUser("Student", UserRoles.Student, hash);
        Unenrolled = MakeUser("Unenrolled", UserRoles.Student, hash);
        OtherInstructor = MakeUser("Other", UserRoles.Instructor, hash);
        Course = new Course
        {
            Title = marker, Description = "Integration course", Instructor = Owner,
            IsPublished = true, EnrollmentOpen = false
        };
        Course.Enrollments.Add(new Enrollment { User = Student, Role = EnrollmentRole.Student });

        MainModule = AddModule("Main", 20);
        EmptyModule = AddModule("Empty", 10);
        DraftModule = AddModule("Draft", 5, published: false);
        DeletedModule = AddModule("Deleted", 1, deleted: true);
        SecondActivity = AddActivity(MainModule, "Assignment", 20, ActivityType.Assignment);
        FirstActivity = AddActivity(MainModule, "Lesson", 10, ActivityType.Lesson);
        FirstActivity.Lesson = new Lesson { ContentMarkdown = LessonMarkdown };
        AddActivity(MainModule, "Draft", 5, ActivityType.Assessment, published: false).Assessment = new Assessment();
        AddActivity(MainModule, "Deleted", 1, ActivityType.Problem, deleted: true);
        AddActivity(DraftModule, "Published child", 0, ActivityType.Lesson);
        AddActivity(DeletedModule, "Published child", 0, ActivityType.Lesson);

        db.Users.AddRange(Owner, Student, Unenrolled, OtherInstructor);
        db.Courses.Add(Course);
        await db.SaveChangesAsync();
        userIds.AddRange([Owner.Id, Student.Id, Unenrolled.Id, OtherInstructor.Id]);
        TrackCourse(Course.Id);
    }

    internal Task<HttpClient> LoginAsync(User user) => api.LoginAsync(user.Email, Password);

    internal void TrackCourse(long id) => courseIds.Add(id);
    internal void TrackFile(long id) => fileIds.Add(id);

    internal async Task<User> AddAdminAsync()
    {
        var admin = MakeUser("Admin", UserRoles.Admin, Owner.PasswordHash);
        await using var db = await api.OpenDbAsync();
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        userIds.Add(admin.Id);
        return admin;
    }

    private User MakeUser(string name, UserRoles role, string hash) => new()
    {
        Email = $"{marker}-{name.ToLowerInvariant()}@example.test",
        FirstName = name, LastName = "Integration", Role = role, PasswordHash = hash
    };

    private CourseModule AddModule(string title, int order, bool published = true, bool deleted = false)
    {
        var module = new CourseModule { Title = title, OrderIndex = order, IsPublished = published, IsDeleted = deleted };
        Course.Modules.Add(module);
        return module;
    }

    private static CourseActivity AddActivity(CourseModule module, string title, int order, ActivityType type,
        bool published = true, bool deleted = false)
    {
        var activity = new CourseActivity
        {
            Title = title, OrderIndex = order, Type = type, IsPublished = published, IsDeleted = deleted
        };
        module.Activities.Add(activity);
        return activity;
    }

    public async ValueTask DisposeAsync()
    {
        if (userIds.Count == 0)
            return;

        await using var db = await api.OpenDbAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        // Include courses owned by fixture users even if a failed assertion prevented recording a receipt.
        var ownedIds = await db.Courses.IgnoreQueryFilters().Where(c => userIds.Contains(c.InstructorId))
            .Select(c => c.Id).ToListAsync();
        var cleanupIds = courseIds.Concat(ownedIds).Distinct().ToArray();
        var modules = db.CourseModules.IgnoreQueryFilters().Where(m => cleanupIds.Contains(m.CourseId));
        var moduleIds = modules.Select(m => m.Id);
        // Bypass soft delete and remove children before their parents, including hidden rows.
        await db.RecentCourses.IgnoreQueryFilters().Where(r => cleanupIds.Contains(r.CourseId)).ExecuteDeleteAsync();
        await db.Enrollments.IgnoreQueryFilters().Where(e => cleanupIds.Contains(e.CourseId)).ExecuteDeleteAsync();
        await db.CourseActivities.IgnoreQueryFilters().Where(a => moduleIds.Contains(a.ModuleId)).ExecuteDeleteAsync();
        await modules.ExecuteDeleteAsync();
        await db.Courses.IgnoreQueryFilters().Where(c => cleanupIds.Contains(c.Id)).ExecuteDeleteAsync();
        if (fileIds.Count > 0)
            await db.FileAssets.IgnoreQueryFilters().Where(f => fileIds.Contains(f.Id)).ExecuteDeleteAsync();
        await db.Users.Where(u => userIds.Contains(u.Id)).ExecuteDeleteAsync();
        await tx.CommitAsync();
    }
}
