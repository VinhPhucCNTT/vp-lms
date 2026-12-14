using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Users;
using Microsoft.EntityFrameworkCore;
using static Backend.Api.Tests.Integration.InstructorAssessmentManagementTests;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class QuestionBankManagementTests(WorkspaceApiFactory api)
{
    private const string Root = "/api/question-bank/instructor";

    [Fact]
    public async Task BankMetadataUsesLiveOwnedCourseAndRealCallerWithBoundedOwnerPagination()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var adminAccount = await data.AddAdminAsync();
        var adminCourse = await AddCourseAsync(adminAccount);
        var foreignCourse = await AddCourseAsync(data.OtherInstructor);
        var deletedCourse = await AddCourseAsync(data.Owner, deleted: true);
        await using var db = await api.OpenDbAsync();
        await db.Courses.Where(course => course.Id == data.Course.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(course => course.IsPublished, false));

        using var guest = api.CreateClient();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var student = await data.LoginAsync(data.Student);
        using var admin = await data.LoginAsync(adminAccount);
        var csrf = await CsrfAsync(owner);
        var otherCsrf = await CsrfAsync(other);
        var studentCsrf = await CsrfAsync(student);
        var adminCsrf = await CsrfAsync(admin);

        await ExpectAsync(guest.GetAsync(Root), HttpStatusCode.Unauthorized);
        await ExpectAsync(student.GetAsync(Root), HttpStatusCode.Forbidden);
        await ExpectAsync(JsonAsync(student, HttpMethod.Post, Root, studentCsrf,
            new { courseId = api.Encode(data.Course.Id), name = "Denied" }), HttpStatusCode.Forbidden);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, Root, null,
            new { courseId = api.Encode(data.Course.Id), name = "Missing antiforgery" }), HttpStatusCode.BadRequest);
        foreach (var courseId in new[] { foreignCourse, deletedCourse, long.MaxValue })
            await ExpectAsync(JsonAsync(owner, HttpMethod.Post, Root, csrf,
                new { courseId = api.Encode(courseId), name = "Denied" }), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, Root, csrf, new { name = "Missing course" }), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, Root, csrf,
            new { courseId = api.Encode(data.Course.Id), name = "Injected", ownerId = data.OtherInstructor.Id }), HttpStatusCode.BadRequest);

        var first = await CreateBank(owner, csrf, data.Course.Id, "  Algebra  ", "  Private practice  ");
        var second = await CreateBank(owner, csrf, data.Course.Id, "Algebra");
        var foreign = await CreateBank(other, otherCsrf, foreignCourse);
        var adminBank = await CreateBank(admin, adminCsrf, adminCourse);
        Assert.Equal("Algebra", first.Name);
        Assert.Equal("Private practice", first.Description);
        Assert.Equal(api.Encode(data.Course.Id), first.CourseId);
        Assert.Equal(data.Course.Title, first.CourseTitle);
        Assert.Equal(0, first.QuestionCount);
        Assert.NotEqual(first.Id, second.Id);

        using (var response = await owner.GetAsync(Root))
        {
            Assert.True(response.Headers.CacheControl?.Private);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var list = await response.Content.ReadFromJsonAsync<PaginatedResponse<ManagedQuestionBank>>();
            Assert.Equal(10, list!.PageSize);
            Assert.Equal(2, list.MaxCount);
        }
        var firstPage = await ReadAsync<PaginatedResponse<ManagedQuestionBank>>(owner.GetAsync(Root + "?pageSize=1"));
        var secondPage = await ReadAsync<PaginatedResponse<ManagedQuestionBank>>(owner.GetAsync(Root + "?pageSize=1&pageNumber=2"));
        Assert.Equal(second.Id, Assert.Single(firstPage.Data).Id);
        Assert.Equal(first.Id, Assert.Single(secondPage.Data).Id);
        Assert.Equal(adminBank.Id, Assert.Single((await ReadAsync<PaginatedResponse<ManagedQuestionBank>>(admin.GetAsync(Root))).Data).Id);
        foreach (var query in new[] { "?pageSize=101", "?pageNumber=0", "?pageNumber=2147483647&pageSize=10" })
            await ExpectAsync(owner.GetAsync(Root + query), HttpStatusCode.BadRequest);

        await ExpectAsync(owner.GetAsync(Bank(foreign.Id)), HttpStatusCode.NotFound);
        await ExpectAsync(admin.GetAsync(Bank(first.Id)), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(admin, HttpMethod.Delete, Bank(first.Id), adminCsrf), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(other, HttpMethod.Put, Bank(first.Id), otherCsrf, new { name = "Denied" }), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, Bank(first.Id), csrf,
            new { name = "Reassociation", courseId = api.Encode(foreignCourse) }), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, Bank(first.Id), csrf, new { name = " " }), HttpStatusCode.BadRequest);
        var updated = await ReadAsync<ManagedQuestionBank>(JsonAsync(owner, HttpMethod.Put, Bank(first.Id), csrf,
            new { name = " Revised ", description = " " }));
        Assert.Equal(first.Id, updated.Id);
        Assert.Equal(first.CourseId, updated.CourseId);
        Assert.Null(updated.Description);
        Assert.Equal(updated, await ReadAsync<ManagedQuestionBank>(owner.GetAsync(Bank(first.Id))));

        var bankId = DecodeId(first.Id);
        var ownership = await db.QuestionBanks.Where(bank => bank.Id == bankId)
            .Select(bank => new { bank.OwnerId, UserId = EF.Property<long>(bank, "UserId") }).SingleAsync();
        Assert.Equal(data.Owner.Id, ownership.OwnerId);
        Assert.Equal(data.Owner.Id, ownership.UserId);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, Bank(first.Id), null), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, Bank(first.Id), csrf), HttpStatusCode.NoContent);
        await ExpectAsync(owner.GetAsync(Bank(first.Id)), HttpStatusCode.NotFound);
        Assert.Single((await ReadAsync<PaginatedResponse<ManagedQuestionBank>>(owner.GetAsync(Root))).Data);
        var removed = await db.QuestionBanks.IgnoreQueryFilters().SingleAsync(bank => bank.Id == bankId);
        Assert.True(removed.IsDeleted);
        Assert.NotNull(removed.DeletedAt);
    }

    [Fact]
    public async Task QuestionsUseAllGradingContractsAndRetainTheirIdsWithinTheLiveOwnedBank()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var otherCsrf = await CsrfAsync(other);
        var bank = await CreateBank(owner, csrf, data.Course.Id);
        var second = await CreateBank(owner, csrf, data.Course.Id);
        var foreign = await CreateBank(other, otherCsrf, await AddCourseAsync(data.OtherInstructor));
        var url = Questions(bank.Id);
        var choice = await CreateQuestion(owner, csrf, bank.Id, new
        {
            type = "MultipleChoice", prompt = "  Choose a signal ", content = new { options = new[]
                { new { text = " Alpha ", isCorrect = true }, new { text = "Beta", isCorrect = false } } }
        });
        var select = await CreateQuestion(owner, csrf, bank.Id, new
        {
            type = "MultipleSelect", prompt = "Choose two", content = new { options = new[]
                { new { text = "First", isCorrect = true }, new { text = "Second", isCorrect = true } } }
        });
        var text = await CreateQuestion(owner, csrf, bank.Id, new
        {
            type = "ShortAnswer", prompt = "Enter a signal", content = new
                { acceptedAnswers = new[] { " \nSignal\r " }, isCaseSensitive = true }
        });
        var boolean = await CreateQuestion(owner, csrf, bank.Id, BooleanQuestion());
        var foreignQuestion = await CreateQuestion(other, otherCsrf, foreign.Id, BooleanQuestion("Foreign key"));
        Assert.Equal("Choose a signal", choice.Prompt);
        Assert.Equal("Alpha", choice.Content!.Value.GetProperty("options")[0].GetProperty("text").GetString());
        Assert.True(select.Content!.Value.GetProperty("options")[1].GetProperty("isCorrect").GetBoolean());
        Assert.Equal("Signal", text.Content!.Value.GetProperty("acceptedAnswers")[0].GetString());
        Assert.True(text.Content.Value.GetProperty("isCaseSensitive").GetBoolean());
        Assert.False(boolean.Content!.Value.GetProperty("correctAnswer").GetBoolean());
        Assert.Equal(4, (await ReadAsync<ManagedQuestionBank>(owner.GetAsync(Bank(bank.Id)))).QuestionCount);

        using (var response = await owner.GetAsync(url + "?pageSize=2&pageNumber=2"))
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.True(response.Headers.CacheControl?.Private);
            var page = await response.Content.ReadFromJsonAsync<PaginatedResponse<ManagedBankQuestion>>();
            Assert.Equal(4, page!.MaxCount);
            Assert.Equal(new[] { select.Id, choice.Id }, page.Data.Select(question => question.Id));
        }
        await ExpectAsync(owner.GetAsync(url + "?pageSize=101"), HttpStatusCode.BadRequest);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.Forbidden);
        await ExpectAsync(other.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(owner.GetAsync(Questions(foreign.Id)), HttpStatusCode.NotFound);
        foreach (var denied in new[] { Questions(second.Id) + "/" + choice.Id, url + "/" + foreignQuestion.Id,
                     Questions(foreign.Id) + "/" + foreignQuestion.Id })
        {
            await ExpectAsync(JsonAsync(owner, HttpMethod.Put, denied, csrf, BooleanQuestion()), HttpStatusCode.NotFound);
            await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, denied, csrf), HttpStatusCode.NotFound);
        }
        await ExpectAsync(JsonAsync(other, HttpMethod.Post, url, otherCsrf, BooleanQuestion()), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, url, null, BooleanQuestion()), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url + "/" + choice.Id, null, BooleanQuestion()), HttpStatusCode.BadRequest);

        var before = choice.Content.Value.GetProperty("options");
        var ids = before.EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray();
        var edit = new { type = "MultipleChoice", prompt = "Edited", content = new { options = new[]
            { new { id = ids[1], text = "Beta edited", isCorrect = true }, new { id = ids[0], text = "Alpha kept", isCorrect = false } } } };
        var updated = await ReadAsync<ManagedBankQuestion>(JsonAsync(owner, HttpMethod.Put, url + "/" + choice.Id, csrf, edit));
        Assert.Equal(choice.Id, updated.Id);
        Assert.Equal(ids.Reverse(), updated.Content!.Value.GetProperty("options").EnumerateArray()
            .Select(item => item.GetProperty("id").GetString()));
        foreach (var payload in new[]
        {
            """{"type":"TrueFalse","prompt":"Updated","content":{"correctAnswer":0}}""",
            """{"type":"TrueFalse","prompt":"Updated","content":{"correctAnswer":true,"correctAnswer":false}}""",
            """{"type":"TrueFalse","prompt":"Updated","points":1,"content":{"correctAnswer":false}}""",
            """{"type":"ShortAnswer","prompt":"Updated","content":{"acceptedAnswers":["A\nB"],"isCaseSensitive":false}}""",
            """{"type":"MultipleChoice","prompt":"Updated","content":{"options":[{"text":"A","isCorrect":true},{"text":"B","isCorrect":true}]}}""",
            """{"type":"MultipleSelect","prompt":"Updated","content":{"options":[{"text":"A","isCorrect":false},{"text":"B","isCorrect":false}]}}"""
        })
        {
            await ExpectAsync(Raw(owner, HttpMethod.Put, url + "/" + choice.Id, csrf, payload), HttpStatusCode.BadRequest);
            await ExpectAsync(Raw(owner, HttpMethod.Post, url, csrf, payload), HttpStatusCode.BadRequest);
        }
        await ExpectAsync(Raw(owner, HttpMethod.Post, url, csrf, new string('x', 128 * 1024 + 1)),
            HttpStatusCode.RequestEntityTooLarge);
        var stored = await ReadAsync<PaginatedResponse<ManagedBankQuestion>>(owner.GetAsync(url));
        Assert.Equal(4, stored.MaxCount);
        var savedChoice = Assert.Single(stored.Data, row => row.Id == choice.Id);
        Assert.Equal(updated.Prompt, savedChoice.Prompt);
        Assert.True(JsonElement.DeepEquals(updated.Content!.Value, savedChoice.Content!.Value));

        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, url + "/" + choice.Id, null), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, url + "/" + choice.Id, csrf), HttpStatusCode.NoContent);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url + "/" + choice.Id, csrf, edit), HttpStatusCode.NotFound);
        Assert.Equal(3, (await ReadAsync<ManagedQuestionBank>(owner.GetAsync(Bank(bank.Id)))).QuestionCount);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, Bank(bank.Id), csrf), HttpStatusCode.NoContent);
        await ExpectAsync(owner.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, url, csrf, BooleanQuestion()), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url + "/" + boolean.Id, csrf, BooleanQuestion()), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, url + "/" + boolean.Id, csrf), HttpStatusCode.NotFound);

        await using var db = await api.OpenDbAsync();
        var removed = await db.Questions.IgnoreQueryFilters().SingleAsync(question => question.Id == DecodeId(choice.Id));
        Assert.True(removed.IsDeleted);
        Assert.NotNull(removed.DeletedAt);
        Assert.False((await db.Questions.IgnoreQueryFilters().SingleAsync(question => question.Id == DecodeId(boolean.Id))).IsDeleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuestionMutationWaitingBehindBankRemovalCannotSave(bool editing)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var bank = await CreateBank(owner, csrf, data.Course.Id);
        var question = await CreateQuestion(owner, csrf, bank.Id, BooleanQuestion());
        var bankId = DecodeId(bank.Id);
        await using var db = await api.OpenDbAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.SqlQuery<long>($"""SELECT id AS "Value" FROM question_banks WHERE id = {bankId} FOR UPDATE""").ToListAsync();

        var removal = JsonAsync(owner, HttpMethod.Delete, Bank(bank.Id), csrf);
        await ObserveBlockedCommand("%UPDATE question_banks%");
        var write = JsonAsync(owner, editing ? HttpMethod.Put : HttpMethod.Post,
            editing ? Questions(bank.Id) + "/" + question.Id : Questions(bank.Id), csrf, BooleanQuestion("Must not save"));
        await ObserveBlockedCommand("%FROM question_banks%FOR UPDATE%");
        await tx.CommitAsync();
        using var removalResult = await removal.WaitAsync(TimeSpan.FromSeconds(10));
        using var writeResult = await write.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.NoContent, removalResult.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, writeResult.StatusCode);
        var row = await db.Questions.IgnoreQueryFilters().SingleAsync(item => item.QuestionBankId == bankId);
        Assert.Equal(question.Id, api.Encode(row.Id));
        Assert.Equal(question.Prompt, row.Text);
    }

    [Fact]
    public async Task CopyChecksBothOwnersAndExactAssociationsAndPersistsAnOrderedIndependentBatch()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var admin = await data.LoginAsync(await data.AddAdminAsync());
        var csrf = await CsrfAsync(owner);
        var sourceCourse = await AddCourseAsync(data.Owner);
        data.TrackCourse(sourceCourse);
        var bank = await CreateBank(owner, csrf, sourceCourse);
        var other = await CreateBank(owner, csrf, data.Course.Id);
        var foreignCourse = await AddCourseAsync(data.OtherInstructor);
        data.TrackCourse(foreignCourse);
        using var foreign = await data.LoginAsync(data.OtherInstructor);
        var foreignCsrf = await CsrfAsync(foreign);
        var foreignBank = await CreateBank(foreign, foreignCsrf, foreignCourse);
        var foreignQuestion = await CreateQuestion(foreign, foreignCsrf, foreignBank.Id, BooleanQuestion());
        var first = await CreateQuestion(owner, csrf, bank.Id, new
        {
            type = "MultipleChoice", prompt = "Original choice",
            content = new { options = new[] { new { text = "Yes", isCorrect = true }, new { text = "No", isCorrect = false } } }
        });
        var second = await CreateQuestion(owner, csrf, bank.Id, BooleanQuestion("Original Boolean"));
        await using var db = await api.OpenDbAsync();
        var activity = await db.CourseActivities.SingleAsync(row => row.ModuleId == data.MainModule.Id && row.Type == ActivityType.Assessment);
        activity.IsPublished = false;
        await db.SaveChangesAsync();
        var path = Detail(api.Encode(activity.Id)) + "/questions";
        async Task<AssessmentQuestionManagementResponse> Snapshot() =>
            await ReadAsync<AssessmentQuestionManagementResponse>(owner.GetAsync(path));
        var revision = (await Snapshot()).Settings.Revision;
        var batch = new { bankId = bank.Id, questionIds = new[] { second.Id, first.Id }, points = 2.5m };

        await ExpectAsync(Conditional(student, HttpMethod.Post, path + "/copy", await CsrfAsync(student), revision, batch), HttpStatusCode.Forbidden);
        await ExpectAsync(Conditional(admin, HttpMethod.Post, path + "/copy", await CsrfAsync(admin), revision, batch), HttpStatusCode.NotFound);
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", null, revision, batch), HttpStatusCode.BadRequest);
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, "0000000000000000", batch), HttpStatusCode.PreconditionFailed);
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, revision,
            new { bankId = foreignBank.Id, questionIds = new[] { foreignQuestion.Id }, points = 1 }), HttpStatusCode.NotFound);
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, revision,
            new { bankId = other.Id, questionIds = batch.questionIds, points = 1 }), HttpStatusCode.NotFound);
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, revision,
            new { bankId = bank.Id, questionIds = new[] { first.Id, foreignQuestion.Id }, points = 1 }), HttpStatusCode.NotFound);
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, revision,
            new { bankId = bank.Id, questionIds = new[] { first.Id, first.Id }, points = 1 }), HttpStatusCode.BadRequest);
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, revision,
            new { bankId = bank.Id, questionIds = Enumerable.Range(10000, 21).Select(id => api.Encode(id)), points = 1 }), HttpStatusCode.BadRequest);
        var unchanged = await Snapshot();
        Assert.Equal(revision, unchanged.Settings.Revision);
        Assert.Empty(unchanged.Questions);

        var copied = await ReadAsync<AssessmentQuestionCopyResponse>(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, revision, batch));
        var saved = await Snapshot();
        Assert.Equal(copied.QuestionIds, saved.Questions.Select(x => x.Id));
        Assert.Equal(new[] { second.Prompt, first.Prompt }, saved.Questions.Select(x => x.Prompt));
        Assert.Equal(new[] { 0, 1 }, saved.Questions.Select(x => x.OrderIndex));
        Assert.All(saved.Questions, row => { Assert.True(row.BankLinked); Assert.Equal(2.5m, row.Points); });
        Assert.True(JsonElement.DeepEquals(first.Content!.Value, saved.Questions[1].Content!.Value));
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, copied.Revision, batch), HttpStatusCode.Conflict);
        Assert.Equal(copied.Revision, (await Snapshot()).Settings.Revision);

        var localEdit = await ReadAsync<AssessmentQuestionMutationResponse>(Conditional(owner, HttpMethod.Put,
            path + "/" + copied.QuestionIds[0], csrf, copied.Revision,
            new { type = "TrueFalse", prompt = "Edited locally", points = 3, content = new { correctAnswer = true } }));
        var original = await db.Questions.AsNoTracking().SingleAsync(row => row.Id == DecodeId(second.Id));
        Assert.False(original.QuestionData.RootElement.GetProperty("correctAnswer").GetBoolean());
        Assert.Equal(second.Prompt, original.Text);
        var modifiedSource = new { type = "TrueFalse", prompt = "Changed source", content = new { correctAnswer = true } };
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, Questions(bank.Id) + "/" + first.Id, csrf, modifiedSource), HttpStatusCode.OK);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, Questions(bank.Id) + "/" + first.Id, csrf), HttpStatusCode.NoContent);
        var after = await Snapshot();
        Assert.True(JsonElement.DeepEquals(first.Content!.Value, after.Questions[1].Content!.Value));
        var removed = await ReadAsync<AssessmentQuestionMutationResponse>(Conditional(owner, HttpMethod.Delete,
            path + "/" + copied.QuestionIds[0], csrf, localEdit.Revision));
        var copyAgain = await ReadAsync<AssessmentQuestionCopyResponse>(Conditional(owner, HttpMethod.Post, path + "/copy", csrf,
            removed.Revision, new { bankId = bank.Id, questionIds = new[] { second.Id }, points = 1 }));
        Assert.NotEqual(copied.QuestionIds[0], Assert.Single(copyAgain.QuestionIds));
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, Bank(bank.Id), csrf), HttpStatusCode.NoContent);
        var assessmentId = await db.Assessments.Where(row => row.ActivityId == activity.Id).Select(row => row.Id).SingleAsync();
        var retained = await db.AssessmentQuestions.IgnoreQueryFilters().AsNoTracking().Where(row => row.AssessmentId == assessmentId)
            .ToListAsync();
        Assert.Equal(3, retained.Count);
        Assert.Equal(DecodeId(first.Id), Assert.Single(retained, row => row.Id == DecodeId(copied.QuestionIds[1])).QuestionId);

        using var fillerContent = JsonDocument.Parse("""{"correctAnswer":false}""");
        db.AssessmentQuestions.AddRange(Enumerable.Range(3, 97).Select(order => new AssessmentQuestion
        {
            AssessmentId = assessmentId, OrderIndex = order, Points = 1, Text = "Capacity fixture",
            QuestionType = QuestionType.TrueFalse, QuestionData = fillerContent
        }));
        await db.SaveChangesAsync();
        var extra = await CreateQuestion(owner, csrf, other.Id, BooleanQuestion());
        var extraSecond = await CreateQuestion(owner, csrf, other.Id, BooleanQuestion());
        await ExpectAsync(Conditional(owner, HttpMethod.Post, path + "/copy", csrf, copyAgain.Revision,
            new { bankId = other.Id, questionIds = new[] { extra.Id, extraSecond.Id }, points = 1 }), HttpStatusCode.BadRequest);
        var atCapacity = await Snapshot();
        Assert.Equal(99, atCapacity.LiveQuestionCount);
        Assert.Equal(copyAgain.Revision, atCapacity.Settings.Revision);
    }

    [Fact]
    public async Task CopyWaitingBehindBankRemovalLeavesDestinationAndRevisionUnchanged()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var bank = await CreateBank(owner, csrf, data.Course.Id);
        var source = await CreateQuestion(owner, csrf, bank.Id, BooleanQuestion());
        await using var db = await api.OpenDbAsync();
        var activity = await db.CourseActivities.SingleAsync(row => row.ModuleId == data.MainModule.Id && row.Type == ActivityType.Assessment);
        activity.IsPublished = false;
        await db.SaveChangesAsync();
        var path = Detail(api.Encode(activity.Id)) + "/questions";
        var before = await ReadAsync<AssessmentQuestionManagementResponse>(owner.GetAsync(path));

        await using var transaction = await db.Database.BeginTransactionAsync();
        var bankKey = DecodeId(bank.Id);
        await db.Database.SqlQuery<long>($"""SELECT id AS "Value" FROM question_banks WHERE id = {bankKey} FOR UPDATE""").ToListAsync();
        var removal = JsonAsync(owner, HttpMethod.Delete, Bank(bank.Id), csrf);
        await ObserveBlockedCommand("%UPDATE question_banks%");
        var copy = Conditional(owner, HttpMethod.Post, path + "/copy", csrf, before.Settings.Revision,
            new { bankId = bank.Id, questionIds = new[] { source.Id }, points = 1 });
        await ObserveBlockedCommand("%FROM question_banks%FOR UPDATE%");
        await transaction.CommitAsync();
        await ExpectAsync(removal, HttpStatusCode.NoContent);
        await ExpectAsync(copy, HttpStatusCode.NotFound);
        var after = await ReadAsync<AssessmentQuestionManagementResponse>(owner.GetAsync(path));
        Assert.Equal(before.Settings.Revision, after.Settings.Revision);
        Assert.Empty(after.Questions);
    }

    [Fact]
    public async Task SourceEditAndSoftRemovalsPreserveLocalCopyAndActiveAndRetainedAttempts()
    {
        const string grading = """
            {"options":[{"id":"original","text":"Original right answer","isCorrect":true},
            {"id":"other","text":"Original wrong answer","isCorrect":false}]}
            """;
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var assessment = await db.Assessments.Include(item => item.Activity)
            .SingleAsync(item => item.Activity.ModuleId == data.MainModule.Id);
        assessment.Activity.IsPublished = true;
        assessment.TimeLimitMinutes = 30;
        assessment.MaxAttempts = 2;
        var (source, copy) = AssessmentQuestionManagementTests.AddBankLinkedCopy(db, data, assessment.Id,
            QuestionType.MultipleChoice, grading, 7.5m);
        await db.SaveChangesAsync();

        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var studentCsrf = await CsrfAsync(student);
        var activity = api.Encode(assessment.ActivityId);
        var studentUrl = StudentUrl(activity);
        var sourceBank = api.Encode(source.QuestionBankId);
        var questionUrl = Questions(sourceBank) + "/" + api.Encode(source.Id);
        var first = await ReadAsync<AssessmentAttemptResponse>(Start(student, studentCsrf, activity));
        var firstUrl = studentUrl + "/attempt/" + first.AssessmentAttemptSqid;

        async Task<AssessmentAttemptDetailResponse> Work(string url)
        {
            using var response = await student.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("isCorrect", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("correctAnswer", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("acceptedAnswers", json, StringComparison.OrdinalIgnoreCase);
            return JsonSerializer.Deserialize<AssessmentAttemptDetailResponse>(json, JsonSerializerOptions.Web)!;
        }

        async Task<AssessmentAttemptDetailResponse> Grade(string url, string question)
        {
            await ExpectAsync(JsonAsync(student, HttpMethod.Post, url + "/question/" + question + "/answer", studentCsrf,
                new { answerData = new { selectedOptionId = "original" }, expectedAnsweredAt = (DateTime?)null }), HttpStatusCode.OK);
            return await ReadAsync<AssessmentAttemptDetailResponse>(JsonAsync(student, HttpMethod.Post, url + "/submit", studentCsrf));
        }

        var firstQuestion = Assert.Single((await Work(firstUrl)).Questions);
        var originalResult = (await Grade(firstUrl, firstQuestion.AttemptQuestionSqid)).Result;
        Assert.Equal(new AssessmentAggregateResult(1, 1, 7.5m, 7.5m, 10), originalResult);
        var second = await ReadAsync<AssessmentAttemptResponse>(JsonAsync(student, HttpMethod.Post, studentUrl + "/start", studentCsrf,
            new { previousAttemptSqid = first.AssessmentAttemptSqid }));
        var secondUrl = studentUrl + "/attempt/" + second.AssessmentAttemptSqid;
        var secondQuestion = Assert.Single((await Work(secondUrl)).Questions);

        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, questionUrl, csrf, BooleanQuestion("Changed source")), HttpStatusCode.OK);
        await VerifyCopyAndAttempts();
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, questionUrl, csrf), HttpStatusCode.NoContent);
        await VerifyCopyAndAttempts();
        await ExpectAsync(JsonAsync(owner, HttpMethod.Delete, Bank(sourceBank), csrf), HttpStatusCode.NoContent);
        await VerifyCopyAndAttempts();
        await ExpectAsync(student.GetAsync(Questions(sourceBank)), HttpStatusCode.Forbidden);
        Assert.Equal(originalResult, (await Grade(secondUrl, secondQuestion.AttemptQuestionSqid)).Result);

        async Task VerifyCopyAndAttempts()
        {
            Assert.Equal(originalResult, (await Work(firstUrl)).Result);
            var resumed = Assert.Single((await Work(secondUrl)).Questions);
            Assert.Equal(secondQuestion.AttemptQuestionSqid, resumed.AttemptQuestionSqid);
            Assert.Equal("MultipleChoice", resumed.QuestionType);
            Assert.Equal(7.5m, resumed.Points);
            Assert.True(JsonElement.DeepEquals(secondQuestion.QuestionData.RootElement, resumed.QuestionData.RootElement));

            var saved = await db.AssessmentQuestions.AsNoTracking().SingleAsync(item => item.Id == copy.Id);
            Assert.Equal(source.Id, saved.QuestionId);
            Assert.Equal("Snapshot", saved.Text);
            Assert.Equal(QuestionType.MultipleChoice, saved.QuestionType);
            Assert.Equal(5, saved.OrderIndex);
            Assert.Equal(7.5m, saved.Points);
            Assert.True(JsonElement.DeepEquals(copy.QuestionData.RootElement, saved.QuestionData.RootElement));
            var weights = await db.AttemptQuestions.AsNoTracking().Where(item => item.AssessmentQuestionId == copy.Id)
                .OrderBy(item => item.Id).ToArrayAsync();
            Assert.Equal(new[] { DecodeId(first.AssessmentAttemptSqid), DecodeId(second.AssessmentAttemptSqid) },
                weights.Select(item => item.AttemptId));
            Assert.All(weights, item => { Assert.Equal(7.5m, item.Points); Assert.Equal(copy.OrderIndex, item.OrderIndex); });
        }
    }

    private async Task<long> AddCourseAsync(User owner, bool deleted = false)
    {
        await using var db = await api.OpenDbAsync();
        var course = new Course { Title = $"Bank fixture {Guid.NewGuid():N}", InstructorId = owner.Id, IsDeleted = deleted };
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        return course.Id;
    }

    private async Task<ManagedQuestionBank> CreateBank(HttpClient client, string csrf, long courseId,
        string name = "Question bank", string? description = null)
    {
        using var response = await JsonAsync(client, HttpMethod.Post, Root, csrf, new { courseId = api.Encode(courseId), name, description });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"Bank creation returned {response.StatusCode}. {body}");
        var bank = JsonSerializer.Deserialize<ManagedQuestionBank>(body, JsonSerializerOptions.Web)!;
        Assert.Equal(Bank(bank.Id), response.Headers.Location?.OriginalString);
        return bank;
    }

    private static Task<ManagedBankQuestion> CreateQuestion(HttpClient client, string csrf, string bankId, object body) =>
        ReadAsync<ManagedBankQuestion>(JsonAsync(client, HttpMethod.Post, Questions(bankId), csrf, body));

    private static async Task<HttpResponseMessage> Raw(HttpClient client, HttpMethod verb, string path, string csrf, string body)
    {
        using var request = new HttpRequestMessage(verb, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private async Task ObserveBlockedCommand(string pattern)
    {
        await using var db = await api.OpenDbAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (true)
        {
            var waiting = await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND usename = current_user
                AND wait_event_type = 'Lock' AND query LIKE {pattern}) AS "Value"
                """).SingleAsync(timeout.Token);
            if (waiting)
                return;
            await Task.Delay(30, timeout.Token);
        }
    }

    private static object BooleanQuestion(string prompt = "Choose False") =>
        new { type = "TrueFalse", prompt, content = new { correctAnswer = false } };
    private static async Task<HttpResponseMessage> Conditional(HttpClient client, HttpMethod method, string path,
        string? csrf, string revision, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Assessment-Revision", revision);
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }
    private long DecodeId(string id) => Assert.Single(api.Sqids.Decode(id));
    private static string Bank(string id) => $"{Root}/{id}";
    private static string Questions(string id) => Bank(id) + "/questions";
}
