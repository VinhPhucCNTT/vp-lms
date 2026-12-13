using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints.Assessment;

public static class QuestionBankEndpoints
{
    private const string Path = "/api/question-bank/instructor";
    private const int MaxMetadataBytes = 32 * 1024;
    private static readonly Error InvalidJson = new("question_bank.invalid_request", "Supply a valid bank management request.");

    public static void AddQuestionBankEndpoints(this IEndpointRouteBuilder routes)
    {
        var banks = routes.MapGroup(Path).RequireAuthorization("IsInstructor");
        banks.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(context);
        });
        banks.MapGet("", List);
        banks.MapPost("", Create).WithMutation(MaxMetadataBytes);
        banks.MapGet("/{bankId}", Get);
        banks.MapPut("/{bankId}", Edit).WithMutation(MaxMetadataBytes);
        banks.MapDelete("/{bankId}", Remove).WithMutation();
        banks.MapGet("/{bankId}/questions", ListQuestions);
        banks.MapPost("/{bankId}/questions", CreateQuestion).WithMutation(AssessmentQuestionAuthoring.MaxRequestBytes);
        banks.MapPut("/{bankId}/questions/{questionId}", EditQuestion).WithMutation(AssessmentQuestionAuthoring.MaxRequestBytes);
        banks.MapDelete("/{bankId}/questions/{questionId}", RemoveQuestion).WithMutation();
    }

    private static async Task<IResult> List(string? pageNumber, string? pageSize, QuestionBankService service,
        CancellationToken ct) => PageRequest.TryCreate(pageNumber, pageSize, out var page)
        ? TypedResults.Ok(await service.ListAsync(page, ct))
        : TypedResults.BadRequest();

    private static async Task<IResult> Get(string bankId, SqidsEncoder<long> sqids, QuestionBankService service,
        CancellationToken ct)
    {
        if (sqids.Decode(bankId) is not [> 0 and var id])
            return TypedResults.NotFound();
        var bank = await service.GetAsync(id, ct);
        return bank is null ? TypedResults.NotFound() : TypedResults.Ok(bank);
    }

    private static async Task<IResult> Create(HttpRequest request, SqidsEncoder<long> sqids, QuestionBankService service,
        CancellationToken ct)
    {
        var (input, error) = await ReadBody<CreateQuestionBankRequest>(request, MaxMetadataBytes, ct);
        if (input is null)
            return error!;
        if (input.CourseId is null || sqids.Decode(input.CourseId) is not [> 0 and var course])
            return TypedResults.BadRequest(new Error("question_bank.invalid_course", "Select an owned course."));

        var result = await service.CreateAsync(course, input, ct);
        if (result.Value is { } saved)
            return TypedResults.Created($"{Path}/{saved.Id}", saved);
        return result.Error!.Code == "notfound" ? TypedResults.NotFound() : TypedResults.BadRequest(result.Error);
    }

    private static async Task<IResult> Edit(string bankId, HttpRequest request, SqidsEncoder<long> sqids,
        QuestionBankService service, CancellationToken ct)
    {
        if (sqids.Decode(bankId) is not [> 0 and var id])
            return TypedResults.NotFound();
        var (input, error) = await ReadBody<EditQuestionBankRequest>(request, MaxMetadataBytes, ct);
        return input is null ? error! : Reply(await service.EditAsync(id, input, ct));
    }

    private static async Task<IResult> Remove(string bankId, SqidsEncoder<long> sqids, QuestionBankService service,
        CancellationToken ct) => sqids.Decode(bankId) is [> 0 and var id] && await service.RemoveAsync(id, ct)
        ? TypedResults.NoContent() : TypedResults.NotFound();

    private static async Task<IResult> ListQuestions(string bankId, string? pageNumber, string? pageSize,
        SqidsEncoder<long> sqids, QuestionBankService service, CancellationToken ct)
    {
        if (sqids.Decode(bankId) is not [> 0 and var id])
            return TypedResults.NotFound();
        if (!PageRequest.TryCreate(pageNumber, pageSize, out var page))
            return TypedResults.BadRequest();
        var questions = await service.ListQuestionsAsync(id, page, ct);
        return questions is null ? TypedResults.NotFound() : TypedResults.Ok(questions);
    }

    private static Task<IResult> CreateQuestion(string bankId, HttpRequest request, SqidsEncoder<long> sqids,
        QuestionBankService service, CancellationToken ct) => WriteQuestion(bankId, null, request, sqids, service, ct);

    private static Task<IResult> EditQuestion(string bankId, string questionId, HttpRequest request,
        SqidsEncoder<long> sqids, QuestionBankService service, CancellationToken ct) =>
        WriteQuestion(bankId, questionId, request, sqids, service, ct);

    private static async Task<IResult> WriteQuestion(string bankId, string? questionId, HttpRequest request,
        SqidsEncoder<long> sqids, QuestionBankService service, CancellationToken ct)
    {
        if (sqids.Decode(bankId) is not [> 0 and var bank])
            return TypedResults.NotFound();
        long? question = null;
        if (questionId is not null)
        {
            if (sqids.Decode(questionId) is not [> 0 and var id])
                return TypedResults.NotFound();
            question = id;
        }
        var (input, error) = await ReadBody<WriteBankQuestionRequest>(request, AssessmentQuestionAuthoring.MaxRequestBytes, ct);
        if (input is null)
            return error!;
        var result = await service.WriteQuestionAsync(bank, question, input, ct);
        return Reply(result);
    }

    private static async Task<IResult> RemoveQuestion(string bankId, string questionId, SqidsEncoder<long> sqids,
        QuestionBankService service, CancellationToken ct) =>
        sqids.Decode(bankId) is [> 0 and var bank] && sqids.Decode(questionId) is [> 0 and var question] &&
        await service.RemoveQuestionAsync(bank, question, ct) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static IResult Reply<T>(Result<T> result) where T : class
    {
        if (result.Value is { } saved)
            return TypedResults.Ok(saved);
        return result.Error!.Code == "notfound" ? TypedResults.NotFound() : TypedResults.BadRequest(result.Error);
    }

    private static Task<(T? Input, IResult? Error)> ReadBody<T>(HttpRequest request, int limit, CancellationToken ct)
        where T : class => AssessmentManagementEndpoints.ReadBodyAsync<T>(request, limit, InvalidJson,
            AssessmentQuestionAuthoring.RequestJson, ct);

    private static RouteHandlerBuilder WithMutation(this RouteHandlerBuilder route, int? size = null)
    {
        if (size is { } bytes)
            route.WithMetadata(new RequestSizeLimitAttribute(bytes));
        return route.AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
    }
}
