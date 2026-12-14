using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Courses;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Content;

public sealed class CodingProblemManagementService(
    IDbContextFactory<AppDbContext> factory, CurrentUserService user, SqidsEncoder<long> sqids)
{
    private const string Reserved = "coding.creation_reserved";

    public async Task<Result<ManagedCodingProblem>> CreateAsync(long moduleId, CodingDraftRequest request, CancellationToken ct)
    {
        if (request.CreationOperationId is not { } operation || operation == Guid.Empty || request.ExpectedRevision is not null ||
            CodingAuthoring.Normalize(request) is not { } settings ||
            CodingAuthoring.NormalizeLanguages(request.Languages) is not { } languages)
            return Failure("invalid_settings", "Supply an operation UUID and valid problem settings.");

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ActivityService.LockAppendAsync(db, moduleId, ct);
        if (!await OwnsModule(db, moduleId, ct))
            return Result.Failure<ManagedCodingProblem>(ResultError.NotFound);

        var historical = Fingerprint(new { Format = "coding:v1", Settings = settings });
        var languageAware = Fingerprint(new { Format = "coding:v2", Settings = settings, Languages = languages });
        var fingerprint = request.Languages is null ? historical : languageAware;
        var existing = await Reservation(db, moduleId, operation, ct);
        if (existing is not null)
        {
            await CodingProblemLock.AcquireAsync(db, existing.Id, shared: true, ct);
            var saved = await ReadAsync(db, existing.Id, ct);
            if (saved is null)
                return Result.Failure<ManagedCodingProblem>(Reserved, "This operation is reserved for an unavailable activity.");
            var matches = existing.CreationFingerprint == fingerprint || (languages is [ProgrammingLanguage.Python] &&
                (existing.CreationFingerprint == historical || existing.CreationFingerprint == languageAware));
            return matches ? Result.Success(saved) :
                Failure("creation_conflict", "This operation was used with different settings.");
        }

        var last = await db.CourseActivities.Where(row => row.ModuleId == moduleId)
            .MaxAsync(row => (int?)row.OrderIndex, ct);
        if (last == int.MaxValue)
            return Failure("order_exhausted", "The module has no remaining activity positions.");
        var activity = new CourseActivity
        {
            ModuleId = moduleId, Type = ActivityType.Problem, Title = settings.Title, OrderIndex = (last ?? -1) + 1,
            IsPublished = false, CreationOperationId = operation, CreationFingerprint = fingerprint,
            Problem = new CodingProblem
            {
                ProblemStatementMarkdown = settings.Statement, ConstraintsMarkdown = settings.Constraints,
                Difficulty = settings.Difficulty, FunctionSignature = "Read from stdin and write to stdout",
                TimeLimitMs = CodingAuthoring.TimeLimitMs, MemoryLimitMb = CodingAuthoring.MemoryLimitMb
            }
        };
        if (await ConfigureLanguagesAsync(db, activity.Problem, languages, ct) is { } error)
            return Result.Failure<ManagedCodingProblem>(error);
        db.CourseActivities.Add(activity);
        await db.SaveChangesAsync(ct);
        var result = await ReadAsync(db, activity.Id, ct);
        if (result is null)
            return Result.Failure<ManagedCodingProblem>(ResultError.NotFound);
        await transaction.CommitAsync(ct);
        return Result.Success(result);
    }

    public async Task<Result<ManagedCodingProblem?>> RecoverAsync(long moduleId, Guid operation, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await OwnsModule(db, moduleId, ct))
            return Result.Failure<ManagedCodingProblem?>(ResultError.NotFound);
        var existing = await Reservation(db, moduleId, operation, ct);
        if (existing is null)
            return Result.Success<ManagedCodingProblem?>(null);
        var saved = await ReadAsync(db, existing.Id, ct);
        return saved is null ? Result.Failure<ManagedCodingProblem?>(Reserved, "This operation is reserved for an unavailable activity.") :
            Result.Success<ManagedCodingProblem?>(saved);
    }

    public async Task<ManagedCodingProblem?> GetAsync(long activityId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        return await ReadAsync(db, activityId, ct);
    }

    public async Task<PaginatedResponse<CodingProblemSummary>> ListAsync(PageRequest page, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var query = Owned(db);
        var rows = await query.OrderBy(row => row.Module.Course.Title).ThenBy(row => row.Module.CourseId)
            .ThenBy(row => row.Module.OrderIndex).ThenBy(row => row.OrderIndex).ThenBy(row => row.Id)
            .Skip((page.PageNumber - 1) * page.PageSize).Take(page.PageSize)
            .Select(row => new { row.Id, row.Module.CourseId, row.ModuleId, Course = row.Module.Course.Title,
                Module = row.Module.Title, row.Title, row.Problem!.Difficulty, row.IsPublished }).ToListAsync(ct);
        return new(page.PageNumber, page.PageSize, await query.CountAsync(ct), rows.Select(row => new CodingProblemSummary(
            sqids.Encode(row.Id), sqids.Encode(row.CourseId), sqids.Encode(row.ModuleId), row.Course, row.Module,
            row.Title, row.Difficulty.ToString(), row.IsPublished)).ToList());
    }

    public Task<Result<ManagedCodingProblem>> EditAsync(long activityId, CodingDraftRequest request, CancellationToken ct) =>
        MutateAsync(activityId, request.ExpectedRevision, true, async (db, activity, problem) =>
        {
            if (request.CreationOperationId is not null || CodingAuthoring.Normalize(request) is not { } settings ||
                CodingAuthoring.NormalizeLanguages(request.Languages) is not { } languages)
                return new("coding.invalid_settings", "Supply a title, valid Markdown, and a supported difficulty.");
            if (request.Languages is not null && await ConfigureLanguagesAsync(db, problem, languages, ct) is { } error)
                return error;
            // The activity timestamp is advanced separately, at PostgreSQL revision precision.
            await Owned(db).Where(row => row.Id == activity.Id).ExecuteUpdateAsync(
                setters => setters.SetProperty(row => row.Title, settings.Title), ct);
            problem.ProblemStatementMarkdown = settings.Statement;
            problem.ConstraintsMarkdown = settings.Constraints;
            problem.Difficulty = settings.Difficulty;
            return null;
        }, ct);

    public Task<Result<ManagedCodingProblem>> SetAvailabilityAsync(long activityId, CodingAvailabilityRequest request, CancellationToken ct) =>
        MutateAsync(activityId, request.ExpectedRevision, false, (_, _, problem) =>
        {
            var result = CodingAvailability.Normalize(request, new(problem.AvailableFrom, problem.AvailableUntil));
            if (!result.IsSuccess)
                return Task.FromResult(result.Error);
            problem.AvailableFrom = result.Value.AvailableFrom;
            problem.AvailableUntil = result.Value.AvailableUntil;
            return Task.FromResult<Error?>(null);
        }, ct);

    public Task<Result<ManagedCodingProblem>> SaveCasesAsync(long activityId, CodingCasesRequest request, CancellationToken ct) =>
        MutateAsync(activityId, request.ExpectedRevision, true, async (db, activity, problem) =>
        {
            if (request.Cases is not { } proposed || !CodingAuthoring.ValidCount(proposed.Length))
                return new("coding.invalid_cases", "Supply at most eight test cases.");

            var existing = await db.ProblemTestCases.Where(test => test.ProblemId == problem.Id).ToListAsync(ct);
            var unassigned = existing.ToDictionary(test => test.Id);
            var ordered = new List<ProblemTestCase>(proposed.Length);
            foreach (var input in proposed)
            {
                if (input is null || input.IsVisible is not { } visible ||
                    !CodingAuthoring.ValidCaseText(input.Input) || !CodingAuthoring.ValidCaseText(input.ExpectedOutput))
                    return new("coding.invalid_case", "Each case needs visibility and text of at most 16 KiB per field.");
                var test = new ProblemTestCase { ProblemId = problem.Id };
                if (input.Id is not null)
                {
                    if (sqids.Decode(input.Id) is not [> 0 and var id] || !unassigned.Remove(id, out var saved))
                        return new("coding.invalid_case_id", "Use each existing case ID at most once and only for this problem.");
                    test = saved;
                }

                test.Input = input.Input!;
                test.ExpectedOutput = input.ExpectedOutput!;
                test.IsVisible = visible;
                ordered.Add(test);
            }

            var occupied = existing.Select(test => test.OrderIndex).ToHashSet();
            var staging = int.MinValue;
            foreach (var test in ordered.Where(test => test.Id != 0))
            {
                while (occupied.Contains(staging))
                    staging++;
                test.OrderIndex = staging++;
            }
            db.ProblemTestCases.RemoveRange(unassigned.Values);
            await db.SaveChangesAsync(ct);

            for (var index = 0; index < ordered.Count; index++)
            {
                var test = ordered[index];
                test.OrderIndex = index;
                if (test.Id == 0)
                    db.ProblemTestCases.Add(test);
            }
            return null;
        }, ct);

    public Task<Result<ManagedCodingProblem>> SetPublicationAsync(long activityId, CodingPublicationRequest request, CancellationToken ct) =>
        MutateAsync(activityId, request.ExpectedRevision, false, async (db, activity, problem) =>
        {
            if (request.IsPublished is not { } published)
                return new("coding.invalid_publication", "Supply the desired publication state.");
            if (published && await PublicationIssueAsync(db, problem, ct) is { } issue)
                return new("coding.publication_invalid", issue);
            if (activity.IsPublished != published)
                await Owned(db).Where(row => row.Id == activity.Id).ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.IsPublished, published), ct);
            return null;
        }, ct, request.IsPublished);

    private async Task<Result<ManagedCodingProblem>> MutateAsync(long activityId, string? revision, bool authoring,
        Func<AppDbContext, CourseActivity, CodingProblem, Task<Error?>> apply, CancellationToken ct, bool? publication = null)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CodingProblemLock.AcquireAsync(db, activityId, shared: false, ct);
        var query = Owned(db).Where(row => row.Id == activityId);
        var activity = await query.AsTracking().Include(row => row.Problem).SingleOrDefaultAsync(ct);
        if (activity?.Problem is not { } problem)
            return Result.Failure<ManagedCodingProblem>(ResultError.NotFound);
        if (string.IsNullOrEmpty(revision))
            return Failure("revision_required", "Read the current problem before saving.");
        if (revision != AssessmentManagementService.RevisionOf(activity))
            return Failure("stale", "The saved problem has changed. Check the saved version before retrying.");
        if (authoring && (activity.IsPublished || await HasHistoryAsync(db, problem.Id, ct)))
            return Failure("frozen", "Editing requires an unpublished problem with no retained submissions.");

        if (await apply(db, activity, problem) is { } error)
            return Result.Failure<ManagedCodingProblem>(error);
        if (publication is null || publication != activity.IsPublished)
        {
            if (AssessmentManagementService.NextRevisionTime(activity.UpdatedAt) is not { } next)
                return Failure("revision_exhausted", "The saved revision cannot be advanced.");
            if (await query.Where(row => row.UpdatedAt == activity.UpdatedAt).ExecuteUpdateAsync(
                setters => setters.SetProperty(row => row.UpdatedAt, next), ct) != 1)
                return Failure("stale", "The saved problem has changed.");
        }
        await db.SaveChangesAsync(ct);
        var saved = await ReadAsync(db, activityId, ct);
        if (saved is null)
            return Result.Failure<ManagedCodingProblem>(ResultError.NotFound);
        await transaction.CommitAsync(ct);
        return Result.Success(saved);
    }

    private IQueryable<CourseActivity> Owned(AppDbContext db) => ActivityService.InstructorListActivities(db)
        .Where(row => row.Type == ActivityType.Problem && !row.Module.IsDeleted && !row.Module.Course.IsDeleted &&
            row.Module.Course.InstructorId == user.UserId);

    private Task<bool> OwnsModule(AppDbContext db, long id, CancellationToken ct) => db.CourseModules
        .AnyAsync(row => row.Id == id && !row.Course.IsDeleted && row.Course.InstructorId == user.UserId, ct);

    private static Task<CourseActivity?> Reservation(AppDbContext db, long moduleId, Guid operation, CancellationToken ct) =>
        db.CourseActivities.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(row => row.ModuleId == moduleId && row.CreationOperationId == operation, ct);

    private static Task<bool> HasHistoryAsync(AppDbContext db, long problemId, CancellationToken ct) =>
        db.ProblemSubmissions.IgnoreQueryFilters().AnyAsync(row => row.ProblemId == problemId, ct);

    private static Task<ProblemTestCase[]> CasesAsync(AppDbContext db, long problemId, CancellationToken ct) =>
        db.ProblemTestCases.AsNoTracking().Where(test => test.ProblemId == problemId).OrderBy(test => test.OrderIndex)
            .Take(new JudgeLifecycleLimits().MaxTestCases + 1).ToArrayAsync(ct);

    private static string Fingerprint<T>(T input) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));

    private static async Task<Error?> ConfigureLanguagesAsync(AppDbContext db, CodingProblem problem,
        ProgrammingLanguage[] languages, CancellationToken ct)
    {
        var retained = new HashSet<ProgrammingLanguage>();
        if (problem.Id != 0)
        {
            var eligible = await db.CompilerProfiles.Where(TrustedCompilerProfiles.Eligible)
                .Where(profile => profile.ProblemId == problem.Id).Select(profile => profile.Id).ToArrayAsync(ct);
            var current = await db.CompilerProfiles.AsTracking().Include(profile => profile.Compiler)
                .Where(profile => profile.ProblemId == problem.Id).OrderBy(profile => profile.Id).ToArrayAsync(ct);
            foreach (var profile in current)
            {
                var language = profile.Compiler.Language;
                if (eligible.Contains(profile.Id) && languages.Contains(language) && retained.Add(language))
                    continue;
                profile.IsDeleted = true;
                profile.DeletedAt = DateTime.UtcNow;
            }
        }
        foreach (var language in languages.Where(language => !retained.Contains(language)))
        {
            var profile = await ApprovedCompilerProfile.ProvisionAsync(db, ct, language);
            if (profile is null)
                return new("coding.profile_conflict", "An approved compiler is unavailable.");
            problem.Profiles.Add(profile);
        }
        return null;
    }

    private static async Task<int> ValidProfileCountAsync(AppDbContext db, long problemId, CancellationToken ct)
    {
        var profiles = db.CompilerProfiles.Where(profile => profile.ProblemId == problemId);
        var eligible = await profiles.Where(TrustedCompilerProfiles.Eligible)
            .Select(profile => profile.Compiler.Language).ToArrayAsync(ct);
        return eligible.Length == eligible.Distinct().Count() && eligible.Length == await profiles.CountAsync(ct)
            ? eligible.Length : 0;
    }

    private static async Task<string?> PublicationIssueAsync(AppDbContext db, CodingProblem problem, CancellationToken ct) =>
        CodingAuthoring.PublicationIssue(problem, await CasesAsync(db, problem.Id, ct),
            await ValidProfileCountAsync(db, problem.Id, ct));

    private async Task<ManagedCodingProblem?> ReadAsync(AppDbContext db, long activityId, CancellationToken ct)
    {
        var row = await Owned(db).Where(activity => activity.Id == activityId)
            .Include(activity => activity.Problem).Include(activity => activity.Module).ThenInclude(module => module.Course)
            .SingleOrDefaultAsync(ct);
        if (row?.Problem is not { } problem)
            return null;
        var cases = await CasesAsync(db, problem.Id, ct);
        var profiles = await db.CompilerProfiles.Where(TrustedCompilerProfiles.Eligible)
            .Where(profile => profile.ProblemId == problem.Id)
            .OrderBy(profile => profile.Id)
            .Select(profile => new { profile.Id, profile.Name, profile.Compiler.Language }).ToArrayAsync(ct);
        return new(sqids.Encode(row.Id), sqids.Encode(row.Module.CourseId), sqids.Encode(row.ModuleId), row.Title,
            problem.ProblemStatementMarkdown, problem.ConstraintsMarkdown, problem.Difficulty.ToString(),
            problem.TimeLimitMs, problem.MemoryLimitMb, row.IsPublished, await HasHistoryAsync(db, problem.Id, ct),
            row.Module.IsPublished && row.Module.Course.IsPublished, AssessmentManagementService.RevisionOf(row),
            profiles.Select(profile => new CompilerProfileResponse(sqids.Encode(profile.Id), profile.Name, profile.Language.ToString())).ToArray(),
            cases.Select(test => new ManagedCodingCase(sqids.Encode(test.Id), test.Input, test.ExpectedOutput, test.IsVisible)).ToArray(),
            CodingAuthoring.PublicationIssue(problem, cases, await ValidProfileCountAsync(db, problem.Id, ct)),
            problem.AvailableFrom, problem.AvailableUntil);
    }

    private static Result<ManagedCodingProblem> Failure(string code, string message) =>
        Result.Failure<ManagedCodingProblem>($"coding.{code}", message);
}
