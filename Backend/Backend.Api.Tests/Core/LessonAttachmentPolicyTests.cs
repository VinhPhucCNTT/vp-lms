using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Content;
using Backend.Persistence.Entities.Content;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backend.Api.Tests.Core;

public sealed class LessonAttachmentPolicyTests
{
    [Theory]
    [InlineData("notes.pdf")]
    [InlineData("Lesson Handout.DOCX")]
    [InlineData("ตัวอย่าง.md")]
    [InlineData("example.PY")]
    [InlineData("template.hpp")]
    public void AllowsApprovedExtensionsCaseInsensitively(string name) =>
        Assert.Null(LessonAttachmentPolicy.Validate(name, 1));

    [Theory]
    [InlineData("../notes.txt", "filename")]
    [InlineData("folder\\notes.txt", "filename")]
    [InlineData("C:notes.txt", "filename")]
    [InlineData("notes\n.txt", "filename")]
    [InlineData("notes\u202e.txt", "filename")]
    [InlineData("notes.txt.", "filename")]
    [InlineData("notes.txt ", "filename")]
    [InlineData("NUL.txt", "filename")]
    [InlineData("notes.txt.html", "extension")]
    [InlineData("readme", "extension")]
    public void RejectsUnsafeNamesAndExtensions(string name, string suffix) =>
        Assert.Equal("lesson.attachment_" + suffix, LessonAttachmentPolicy.Validate(name, 1)?.Code);

    [Fact]
    public void ValidatesFilenameAndLengthBounds()
    {
        Assert.Null(LessonAttachmentPolicy.Validate(new string('a', 196) + ".txt", LessonAttachmentPolicy.MaxFileBytes));
        Assert.NotNull(LessonAttachmentPolicy.Validate(new string('a', 197) + ".txt", 1));
        Assert.Same(LessonAttachmentPolicy.InvalidSize, LessonAttachmentPolicy.Validate("a.txt", 0));
        Assert.Same(LessonAttachmentPolicy.InvalidSize, LessonAttachmentPolicy.Validate("a.txt", LessonAttachmentPolicy.MaxFileBytes + 1));
    }

    [Fact]
    public async Task StagingBoundsActualBytesAndDiscardsAnOversizedOrEmptyBody()
    {
        var root = Directory.CreateTempSubdirectory("vp-lms-lesson-policy-");
        try
        {
            var service = new FileService(Options.Create(new Backend.Api.Core.Common.FileOptions { RootPath = root.FullName }),
                null!, null!, null!, NullLogger<FileService>.Instance);
            foreach (var length in new[] { 0, LessonAttachmentPolicy.MaxFileBytes, LessonAttachmentPolicy.MaxFileBytes + 1 })
            {
                using var stream = new MemoryStream(new byte[length]);
                var result = await service.StageLessonAttachmentAsync(new MisreportedFormFile(stream), 1, CancellationToken.None);
                if (length == LessonAttachmentPolicy.MaxFileBytes)
                {
                    var asset = Assert.IsType<FileAsset>(result.Value);
                    Assert.Equal(length, asset.SizeInBytes);
                    Assert.Equal(LessonAttachmentPolicy.DownloadType, asset.ContentType);
                    Assert.NotNull(asset.Sha256Hash);
                    Assert.Single(root.GetFiles("*", SearchOption.AllDirectories));
                    service.RemoveStoredLessonAttachment(asset);
                }
                else
                {
                    Assert.Same(LessonAttachmentPolicy.InvalidSize, result.Error);
                }
                Assert.Empty(root.GetFiles("*", SearchOption.AllDirectories));
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void PathContainmentUsesDirectoryBoundariesAndRejectsAmbiguousSegments()
    {
        var root = Path.GetFullPath("test-root");
        var lessonRoot = Path.Combine(root, "lesson-attachments");
        var path = Assert.IsType<string>(FileStoragePath.Resolve(root, @"lesson-attachments\2026/12/example.pdf"));
        Assert.True(FileStoragePath.IsBelow(lessonRoot, path));
        Assert.False(FileStoragePath.IsBelow(lessonRoot, lessonRoot));
        Assert.False(FileStoragePath.IsBelow(lessonRoot, Path.Combine(root, "lesson-attachments-public", "file.txt")));
        Assert.Equal(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(),
            FileStoragePath.IsBelow(lessonRoot, Path.Combine(root, "LESSON-ATTACHMENTS", "example.pdf")));
        Assert.Null(FileStoragePath.Resolve(root, "../outside.txt"));
        Assert.Null(FileStoragePath.Resolve(root, "lesson-attachments/../outside.txt"));
        Assert.Null(FileStoragePath.Resolve(root, "lesson-attachments./file.txt"));
        Assert.Null(FileStoragePath.Resolve(root, "lesson-attachments/file.txt:stream"));
        Assert.Null(FileStoragePath.Resolve(root, Path.Combine(root, "file.txt")));
    }

    [Fact]
    public void UploadIdentityUsesNameActualLengthAndHashAndMetadataStaysMinimal()
    {
        static FileAsset File(string name = "x.txt", long length = 12, string? hash = "AB") =>
            new() { OriginalFileName = name, SizeInBytes = length, Sha256Hash = hash };

        Assert.True(LessonAttachmentPolicy.SameUpload(File(), File()));
        Assert.False(LessonAttachmentPolicy.SameUpload(File(), File("X.txt")));
        Assert.False(LessonAttachmentPolicy.SameUpload(File(), File(length: 13)));
        Assert.False(LessonAttachmentPolicy.SameUpload(File(), File(hash: "CD")));
        Assert.False(LessonAttachmentPolicy.SameUpload(File(hash: null), File(hash: null)));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(
            new LessonAttachmentRecoveryResponse("saved", new("opaque", "x.txt", 12)), JsonSerializerOptions.Web));
        Assert.Equal(new[] { "id", "originalFileName", "sizeInBytes" }, json.RootElement
            .GetProperty("attachment").EnumerateObject().Select(p => p.Name));
    }

    private sealed class MisreportedFormFile(Stream stream) : IFormFile
    {
        public string ContentType => "text/html";
        public string ContentDisposition => "";
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length => 1;
        public string Name => "file";
        public string FileName => "lesson.txt";
        public Stream OpenReadStream() => stream;
        public void CopyTo(Stream target) => stream.CopyTo(target);
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) =>
            stream.CopyToAsync(target, cancellationToken);
    }
}
