using Backend.Api.Core.Common;
using Backend.Api.Core.Types;

namespace Backend.Api.Tests.Core;

public sealed class AssignmentManagementContractTests
{
    internal static AssignmentCreateRequest Request(string mode = "Both") => new(
        Guid.NewGuid(), "  Assignment  ", "# Instructions\n  ", mode, [".txt", ".pdf"], 1, 1, 3, 30,
        "2020-01-01T07:00:00+07:00", "2099-01-01T00:00:00Z");

    [Fact]
    public void FingerprintUsesTheOriginalEffectiveSettings()
    {
        var request = Request();
        var input = Validate(request).Value!;
        Assert.Equal("Assignment", input.Text.Title);
        Assert.Equal(request.ContentMarkdown, input.Text.ContentMarkdown);
        Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), input.OpenDate);
        Assert.Equal(new[] { ".pdf", ".txt" }, input.AllowedExtensions);
        Assert.Equal(64, input.Fingerprint().Length);

        var equivalent = request with
        {
            CreationOperationId = Guid.NewGuid(), Title = "Assignment", AllowedExtensions = [" .PDF ", ".Txt", ".PDF"],
            OpenDate = "2020-01-01T00:00:00.000000Z"
        };
        Assert.Equal(input.Fingerprint(), Validate(equivalent).Value!.Fingerprint());
        foreach (var changed in new[]
        {
            request with { Title = "Different" }, request with { ContentMarkdown = request.ContentMarkdown!.TrimEnd() },
            request with { SubmissionType = "Text" }, request with { AllowedExtensions = null },
            request with { MaxFileSizeKb = 2 }, request with { MaxFileCount = null },
            request with { MinTextLength = 4 }, request with { MaxTextLength = 31 },
            request with { OpenDate = null }, request with { CloseDate = null }
        })
            Assert.NotEqual(input.Fingerprint(), Validate(changed).Value!.Fingerprint());
    }

    [Fact]
    public void IrrelevantSettingsAreIgnoredAndUnrestrictedExtensionsAreNull()
    {
        var text = Request("Text");
        Assert.Equal(Validate(text).Value!.Fingerprint(),
            Validate(text with { AllowedExtensions = [], MaxFileSizeKb = -1, MaxFileCount = -2 }).Value!.Fingerprint());
        var file = Request("File") with { AllowedExtensions = null, MinTextLength = -4, MaxTextLength = -1 };
        var input = Validate(file).Value!;
        Assert.Null(input.AllowedExtensions);
        Assert.Null(input.MinTextLength);
        Assert.Null(input.MaxTextLength);
        Assert.Equal(0, Validate(text).Value!.MaxFileSizeKb);
    }

    [Fact]
    public void InvalidInputsReportTheRelevantField()
    {
        var request = Request();
        foreach (var (invalid, field) in new[]
        {
            (request with { Title = " " }, "title"),
            (request with { Title = "a\0b" }, "title"),
            (request with { ContentMarkdown = null }, "markdown"),
            (request with { ContentMarkdown = new string('m', LessonText.MaxMarkdownLength + 1) }, "markdown"),
            (request with { SubmissionType = null }, "submission_type"),
            (request with { SubmissionType = "2" }, "submission_type"),
            (request with { AllowedExtensions = [] }, "extensions"),
            (request with { AllowedExtensions = [".tar.gz", null] }, "extensions"),
            (request with { MaxFileSizeKb = null }, "file_limits"),
            (request with { MaxFileSizeKb = 1025 }, "file_limits"),
            (request with { MaxFileCount = 0 }, "file_limits"),
            (request with { MinTextLength = -1 }, "text_limits"),
            (request with { MaxTextLength = 0 }, "text_limits"),
            (request with { MinTextLength = 31 }, "text_limits"),
            (request with { MaxTextLength = 10_001 }, "text_limits"),
            (request with { OpenDate = "2020-01-01T07:00:00" }, "dates"),
            (request with { OpenDate = "2020-02-30T00:00:00Z" }, "dates"),
            (request with { CloseDate = "2020-01-01T00:00:00Z" }, "dates")
        })
            Assert.Equal($"assignment.invalid_{field}", Validate(invalid).Error?.Code);
    }

    private static Result<AssignmentCreation> Validate(AssignmentCreateRequest request) =>
        AssignmentCreation.Normalize(request, maxFileKb: 1024, maxText: 10_000);
}
