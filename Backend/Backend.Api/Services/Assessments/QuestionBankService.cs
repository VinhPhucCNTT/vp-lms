using System.Data;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Assessments;

internal sealed class QuestionBankService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    SqidsEncoder<long> sqids)
{
    private static readonly Error NotFound = new("notfound", "The requested resource was not found.");

    internal async Task<PaginatedResponse<ManagedQuestionBank>> ListAsync(PageRequest page, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var banks = OwnedBanks(db).AsNoTracking();
        var total = await banks.CountAsync(ct);
        var rows = await Summaries(db, banks.OrderByDescending(bank => bank.Id)
            .Skip((page.PageNumber - 1) * page.PageSize).Take(page.PageSize)).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return new(page.PageNumber, page.PageSize, total, rows.Select(Map).ToList());
    }

    internal async Task<ManagedQuestionBank?> GetAsync(long bankId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await FindSummaryAsync(db, bankId, ct);
    }

    internal async Task<Result<ManagedQuestionBank>> CreateAsync(long courseId, CreateQuestionBankRequest request, CancellationToken ct)
    {
        var metadata = ValidateMetadata(request.Name, request.Description);
        if (!metadata.IsSuccess)
            return Result.Failure<ManagedQuestionBank>(metadata.Error!);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ownerId = currentUser.UserId;
        var course = await db.Courses.AsNoTracking()
            .Where(course => course.Id == courseId && course.InstructorId == ownerId)
            .Select(course => new { course.Title }).SingleOrDefaultAsync(ct);
        var owner = await db.Users.SingleOrDefaultAsync(user => user.Id == ownerId, ct);
        if (course is null || owner is null)
            return Result.Failure<ManagedQuestionBank>(NotFound);

        var (name, description) = metadata.Value;
        var bank = new QuestionBank
        {
            CourseId = courseId, OwnerId = ownerId, User = owner,
            Name = name, Description = description
        };
        db.QuestionBanks.Add(bank);
        await db.SaveChangesAsync(ct);
        return Result.Success(Map(new(bank.Id, courseId, course.Title, name, description, 0)));
    }

    internal async Task<Result<ManagedQuestionBank>> EditAsync(long bankId, EditQuestionBankRequest request, CancellationToken ct)
    {
        var metadata = ValidateMetadata(request.Name, request.Description);
        if (!metadata.IsSuccess)
            return Result.Failure<ManagedQuestionBank>(metadata.Error!);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockOwnedBankAsync(db, bankId, currentUser.UserId, ct))
            return Result.Failure<ManagedQuestionBank>(NotFound);

        var bank = await OwnedBanks(db).SingleAsync(bank => bank.Id == bankId, ct);
        (bank.Name, bank.Description) = metadata.Value;
        await db.SaveChangesAsync(ct);
        var saved = await FindSummaryAsync(db, bankId, ct);
        await transaction.CommitAsync(ct);
        return Result.Success(saved!);
    }

    internal async Task<bool> RemoveAsync(long bankId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = DateTime.UtcNow;
        // UPDATE takes the same row lock that question mutations hold until commit.
        var removed = await OwnedBanks(db).Where(bank => bank.Id == bankId).ExecuteUpdateAsync(setters => setters
            .SetProperty(bank => bank.IsDeleted, true)
            .SetProperty(bank => bank.DeletedAt, now)
            .SetProperty(bank => bank.UpdatedAt, now), ct);
        return removed != 0;
    }

    internal async Task<PaginatedResponse<ManagedBankQuestion>?> ListQuestionsAsync(long bankId, PageRequest page,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await OwnedBanks(db).AnyAsync(bank => bank.Id == bankId, ct))
            return null;

        var questions = db.Questions.AsNoTracking().Where(question => question.QuestionBankId == bankId);
        var total = await questions.CountAsync(ct);
        var rows = await questions.OrderByDescending(question => question.Id)
            .Skip((page.PageNumber - 1) * page.PageSize).Take(page.PageSize).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        var saved = new List<ManagedBankQuestion>(rows.Count);
        foreach (var row in rows)
        {
            using var data = row.QuestionData;
            saved.Add(MapQuestion(row));
        }
        return new(page.PageNumber, page.PageSize, total, saved);
    }

    internal async Task<Result<ManagedBankQuestion>> WriteQuestionAsync(long bankId, long? questionId,
        WriteBankQuestionRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockOwnedBankAsync(db, bankId, currentUser.UserId, ct))
            return Result.Failure<ManagedBankQuestion>(NotFound);

        var question = questionId is { } id ? await FindQuestionAsync(db, bankId, id, ct) : null;
        if (questionId is not null && question is null)
            return Result.Failure<ManagedBankQuestion>(NotFound);

        var header = AssessmentQuestionAuthoring.ValidateHeader(request.Type, request.Prompt);
        if (!header.IsSuccess)
            return Result.Failure<ManagedBankQuestion>(header.Error!);
        var (type, prompt) = header.Value;
        using var previous = question?.QuestionData;
        var validated = AssessmentQuestionAuthoring.ValidateContent(type, request.Content, question?.QuestionType, previous);
        if (validated.Value is not { } content)
            return Result.Failure<ManagedBankQuestion>(validated.Error!);
        using var savedContent = content;

        if (question is null)
        {
            question = new Question { QuestionBankId = bankId, QuestionType = type, Text = prompt, QuestionData = content };
            db.Questions.Add(question);
        }
        else
        {
            question.QuestionType = type;
            question.Text = prompt;
            question.QuestionData = content;
        }
        await db.SaveChangesAsync(ct);
        var saved = MapQuestion(question);
        await transaction.CommitAsync(ct);
        return Result.Success(saved);
    }

    internal async Task<bool> RemoveQuestionAsync(long bankId, long questionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockOwnedBankAsync(db, bankId, currentUser.UserId, ct))
            return false;
        var now = DateTime.UtcNow;
        var removed = await db.Questions.Where(question => question.Id == questionId && question.QuestionBankId == bankId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(question => question.IsDeleted, true)
                .SetProperty(question => question.DeletedAt, now).SetProperty(question => question.UpdatedAt, now), ct);
        await transaction.CommitAsync(ct);
        return removed != 0;
    }

    internal static Result<(string Name, string? Description)> ValidateMetadata(string? name, string? description)
    {
        if (AssessmentQuestionAuthoring.CleanText(name, 200) is not { } cleanName)
            return Result.Failure<(string, string?)>("question_bank.invalid_name", "Enter a bank name of up to 200 characters.");
        if (string.IsNullOrWhiteSpace(description))
            return Result.Success<(string, string?)>((cleanName, null));
        if (AssessmentQuestionAuthoring.CleanText(description, 2000) is not { } cleanDescription)
            return Result.Failure<(string, string?)>("question_bank.invalid_description", "Enter a description of up to 2,000 characters.");
        return Result.Success<(string, string?)>((cleanName, cleanDescription));
    }

    private IQueryable<QuestionBank> OwnedBanks(AppDbContext db) =>
        db.QuestionBanks.Where(bank => bank.OwnerId == currentUser.UserId);

    // Assessment copies take the assessment lock before calling this helper.
    internal static async Task<bool> LockOwnedBankAsync(AppDbContext db, long bankId, long ownerId, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<long>($"""
            SELECT id AS "Value" FROM question_banks
            WHERE id = {bankId} AND owner_id = {ownerId} AND NOT is_deleted
            FOR UPDATE
            """).ToListAsync(ct);
        return rows.Count == 1;
    }

    private static Task<Question?> FindQuestionAsync(AppDbContext db, long bankId, long questionId, CancellationToken ct) =>
        db.Questions.SingleOrDefaultAsync(question => question.Id == questionId && question.QuestionBankId == bankId, ct);

    private async Task<ManagedQuestionBank?> FindSummaryAsync(AppDbContext db, long bankId, CancellationToken ct)
    {
        var summary = await Summaries(db, OwnedBanks(db).AsNoTracking().Where(bank => bank.Id == bankId))
            .SingleOrDefaultAsync(ct);
        return summary is null ? null : Map(summary);
    }

    private static IQueryable<BankSummary> Summaries(AppDbContext db, IQueryable<QuestionBank> banks) => banks
        .Select(bank => new BankSummary(bank.Id, bank.CourseId,
            db.Courses.Where(course => course.Id == bank.CourseId && course.InstructorId == bank.OwnerId)
                .Select(course => course.Title).FirstOrDefault(),
            bank.Name, bank.Description, bank.Questions.Count));

    private ManagedQuestionBank Map(BankSummary row) =>
        new(sqids.Encode(row.Id), sqids.Encode(row.CourseId), row.CourseTitle, row.Name, row.Description, row.QuestionCount);

    private ManagedBankQuestion MapQuestion(Question question)
    {
        var content = AssessmentQuestionAuthoring.OwnerContent(question.QuestionType, question.QuestionData);
        return new(sqids.Encode(question.Id), sqids.Encode(question.QuestionBankId), question.QuestionType.ToString(),
            question.Text, content, content is null ? "This saved question has unsupported grading content." : null);
    }

    private sealed record BankSummary(long Id, long CourseId, string? CourseTitle, string Name, string? Description, int QuestionCount);
}
