using Backend.Api.Services.Development;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Courses;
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

            if (upgrade)
            {
                await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
                await AddLegacyWelcomeRowsAsync(db);
                Assert.Empty(await db.Database.SqlQueryRaw<int>("""
                    SELECT order_index AS "Value" FROM course_activities
                    WHERE is_deleted = false GROUP BY module_id, order_index HAVING count(*) > 1
                    """).ToListAsync());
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

            if (upgrade)
                await AssertLegacyRowsAsync(db);

            var workingDirectory = Directory.GetCurrentDirectory();
            try
            {
                Directory.SetCurrentDirectory(FindApiSource());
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
    }
}
