using System.Net;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using static Backend.Api.Tests.Integration.InstructorAssessmentManagementTests;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AssessmentSettingsSynchronizationTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task StartWaitingBehindSettingsReadsCommittedValuesWhileOtherAssessmentCanStart()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var first = await SeedPublishedAsync(api, data, 30);
        var unrelated = await SeedPublishedAsync(api, data, 31, activityId: first.ActivityId + (1L << 32));
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var studentCsrf = await CsrfAsync(student);
        var id = api.Encode(first.ActivityId);
        var revision = (await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(id)))).Revision;
        await using var blocker = await api.OpenDbAsync();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM assessments WHERE id = {first.Id} FOR UPDATE");
        var edit = ReadAsync<ManagedAssessmentResponse>(Edit(owner, csrf, id, new { timeLimitMinutes = 25 }, revision));
        Task<AssessmentAttemptResponse>? start = null;
        try
        {
            await WaitForLockAsync(first.ActivityId, "ExclusiveLock", granted: true, count: 1);
            start = ReadAsync<AssessmentAttemptResponse>(Start(student, studentCsrf, id));
            await WaitForLockAsync(first.ActivityId, "ShareLock", granted: false, count: 1);
            var independent = await ReadAsync<AssessmentAttemptResponse>(Start(student, studentCsrf, api.Encode(unrelated.ActivityId)))
                .WaitAsync(TimeSpan.FromSeconds(10));
            AssertDeadline(independent, 10);
        }
        finally
        {
            await tx.RollbackAsync();
            await edit.WaitAsync(TimeSpan.FromSeconds(10));
            if (start is not null) await start.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(25, (await edit).TimeLimitMinutes);
        AssertDeadline(await start!, 25);
    }

    [Fact]
    public async Task ConcurrentSharedStartsHoldSettingsWriteUntilCommitOrRollback()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var assessment = await SeedPublishedAsync(api, data, 30);
        await using var db = await api.OpenDbAsync();
        db.Enrollments.Add(new Enrollment { CourseId = data.Course.Id, UserId = data.Unenrolled.Id, Role = EnrollmentRole.Student });
        await db.SaveChangesAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var peer = await data.LoginAsync(data.Unenrolled);
        var ownerCsrf = await CsrfAsync(owner);
        var studentCsrf = await CsrfAsync(student);
        var peerCsrf = await CsrfAsync(peer);
        var id = api.Encode(assessment.ActivityId);
        var revision = (await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(id)))).Revision;

        // SELECTs still run, but each attempt INSERT waits once its start holds both advisory locks.
        await using var blocker = await api.OpenDbAsync();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlRawAsync("LOCK TABLE assessment_attempts IN SHARE MODE");
        using var cancelPeer = new CancellationTokenSource();
        var start = ReadAsync<AssessmentAttemptResponse>(Start(student, studentCsrf, id));
        var peerStart = Start(peer, peerCsrf, id, ct: cancelPeer.Token);
        Task<ManagedAssessmentResponse>? edit = null;
        try
        {
            await WaitForLockAsync(assessment.ActivityId, "ShareLock", granted: true, count: 2);
            edit = ReadAsync<ManagedAssessmentResponse>(Edit(owner, ownerCsrf, id, new { timeLimitMinutes = 50 }, revision));
            await WaitForLockAsync(assessment.ActivityId, "ExclusiveLock", granted: false, count: 1);
            Assert.False(edit.IsCompleted);
            await cancelPeer.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                using var response = await peerStart.WaitAsync(TimeSpan.FromSeconds(10));
            });
            await WaitForLockAsync(assessment.ActivityId, "ShareLock", granted: true, count: 1);
            Assert.False(await db.AssessmentAttempts.AnyAsync(a => a.AssessmentId == assessment.Id));
        }
        finally
        {
            await cancelPeer.CancelAsync();
            await tx.RollbackAsync();
            await start.WaitAsync(TimeSpan.FromSeconds(10));
            if (edit is not null) await edit.WaitAsync(TimeSpan.FromSeconds(10));
        }

        var original = await start;
        AssertDeadline(original, 10);
        Assert.Equal(50, (await edit!).TimeLimitMinutes);
        var rows = await db.AssessmentAttempts.Where(a => a.AssessmentId == assessment.Id).Include(a => a.Questions).ToListAsync();
        var committed = Assert.Single(rows);
        Assert.Equal(data.Student.Id, committed.StudentId);
        Assert.Equal(TimeSpan.FromMinutes(10), committed.ExpiresAt - committed.StartedAt);
        Assert.Equal(2.5m, Assert.Single(committed.Questions).Points);
        var resumed = await ReadAsync<AssessmentAttemptResponse>(Start(student, studentCsrf, id));
        Assert.Equal(original.AssessmentAttemptSqid, resumed.AssessmentAttemptSqid);
        AssertDeadline(resumed, 10);
        AssertDeadline(await ReadAsync<AssessmentAttemptResponse>(Start(peer, peerCsrf, id)), 50);
    }

    private async Task WaitForLockAsync(long activityId, string mode, bool granted, int count)
    {
        await using var db = await api.OpenDbAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            while (true)
            {
                var actual = await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value"
                    FROM pg_locks AS assessment_lock
                    WHERE locktype = 'advisory' AND objsubid = 2 AND mode = {mode} AND granted = {granted}
                        AND ((classid::bigint << 32) | objid::bigint) = {activityId}
                        AND (mode <> 'ShareLock' OR EXISTS (
                            SELECT 1 FROM pg_locks AS student_lock WHERE student_lock.pid = assessment_lock.pid
                                AND student_lock.locktype = 'advisory' AND student_lock.objsubid = 1
                                AND student_lock.mode = 'ExclusiveLock' AND student_lock.granted))
                    """).SingleAsync(timeout.Token);
                if (actual == count) return;
                await Task.Delay(30, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            Assert.Fail($"Expected {count} PostgreSQL {mode} locks for activity {activityId} with granted={granted}.");
        }
    }

    private static void AssertDeadline(AssessmentAttemptResponse attempt, int minutes) =>
        Assert.InRange(((attempt.ExpiresAt - attempt.StartedAt)!.Value - TimeSpan.FromMinutes(minutes)).Duration().Ticks, 0, 9);
}
