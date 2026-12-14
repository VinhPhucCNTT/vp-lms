using System.Reflection;
using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Endpoints;
using Backend.Persistence.Entities.Courses;
using Microsoft.AspNetCore.Http;
using Sqids;

namespace Backend.Api.Tests.Core;

public class LessonReadContractTests
{
    [Fact]
    public void LessonResponseSerializesActivityMetadataAndMarkdown()
    {
        var activityId = new SqidsEncoder<long>().Encode(42);
        const string markdown = "# Heading\n\n`example`";
        var response = new LessonResponse(
            new ActivityDetailResponse(activityId, ActivityType.Lesson, "Lesson", 1,
                null, null, DateTime.UnixEpoch, DateTime.UnixEpoch),
                new LessonInfo(markdown, []));

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(response, JsonSerializerOptions.Web));
        var activity = json.RootElement.GetProperty("activityInfo");
        Assert.Equal(activityId, activity.GetProperty("id").GetString());
        Assert.Equal(0, activity.GetProperty("type").GetInt32());
        Assert.Equal(JsonValueKind.Null, activity.GetProperty("availableFrom").ValueKind);
        Assert.Equal(markdown, json.RootElement.GetProperty("info").GetProperty("contentMarkdown").GetString());
        Assert.Empty(json.RootElement.GetProperty("info").GetProperty("attachments").EnumerateArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidActivityIdIsRejectedBeforeCallingTheService(bool multipleIds)
    {
        var encoder = new SqidsEncoder<long>();
        var id = multipleIds ? encoder.Encode(42, 43) : "!";
        var method = typeof(LessonEndpoints).GetMethod("HandleGetById", BindingFlags.NonPublic | BindingFlags.Static)!;
        var task = (Task)method.Invoke(null, [id, encoder, null, new DefaultHttpContext(), CancellationToken.None])!;
        await task;
        var result = (INestedHttpResult)task.GetType().GetProperty("Result")!.GetValue(task)!;
        Assert.Equal(400, ((IStatusCodeHttpResult)result.Result).StatusCode);
    }
}
