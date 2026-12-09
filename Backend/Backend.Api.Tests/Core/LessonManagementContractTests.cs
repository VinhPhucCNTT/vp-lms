using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;

namespace Backend.Api.Tests.Core;

public class LessonManagementContractTests
{
    [Fact]
    public void NormalizesOnlyTitleAndFingerprintsOriginalFields()
    {
        var text = Assert.IsType<LessonText>(LessonText.Normalize(" \tLesson  ", " \r\n# A \n").Value);
        Assert.Equal("Lesson", text.Title);
        Assert.Equal(" \r\n# A \n", text.ContentMarkdown);
        Assert.Matches("^[0-9A-F]{64}$", text.CreationFingerprint());
        Assert.Equal(text.CreationFingerprint(), LessonText.Normalize("Lesson", text.ContentMarkdown).Value!.CreationFingerprint());
        Assert.NotEqual(text.CreationFingerprint(), (text with { ContentMarkdown = " \n# A \n" }).CreationFingerprint());
        Assert.NotEqual(new LessonText("a", "bc").CreationFingerprint(), new LessonText("ab", "c").CreationFingerprint());
        Assert.True(LessonText.Normalize("Valid", "").IsSuccess);
        Assert.True(LessonText.Normalize("Valid", " \r\n").IsSuccess);
    }

    [Fact]
    public void ValidatesUtf16BoundariesAndRejectsNullCharacters()
    {
        var emoji = string.Concat(Enumerable.Repeat("😀", LessonText.MaxMarkdownLength / 2));
        Assert.True(LessonText.Normalize(new string('t', 200), emoji).IsSuccess);
        Assert.False(LessonText.Normalize(new string('t', 201), "").IsSuccess);
        Assert.False(LessonText.Normalize("Title", emoji + "x").IsSuccess);
        Assert.False(LessonText.Normalize(" \r\n", "").IsSuccess);
        Assert.False(LessonText.Normalize("a\0b", "").IsSuccess);
        Assert.False(LessonText.Normalize("Title", null).IsSuccess);
        Assert.False(LessonText.Normalize("Title", "a\0b").IsSuccess);
    }

    [Fact]
    public void LessonMutationContractsKeepServerFieldsAndRequireExplicitPublication()
    {
        var json = JsonSerializerOptions.Web;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LessonCreateRequest>(
            """{"title":"Lesson","contentMarkdown":"","isPublished":true}""", json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LessonEditRequest>(
            """{"title":"Lesson","contentMarkdown":"","orderIndex":3}""", json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LessonPublicationRequest>(
            """{"isPublished":"false"}""", json));
        Assert.Null(JsonSerializer.Deserialize<LessonPublicationRequest>("{}", json)!.IsPublished);
        Assert.False(JsonSerializer.Deserialize<LessonPublicationRequest>("""{"isPublished":false}""", json)!.IsPublished);
    }
}
