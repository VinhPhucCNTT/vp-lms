using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;

namespace Backend.Api.Tests.Core;

public sealed class ModuleManagementContractTests
{
    [Theory]
    [InlineData(null, null, "module.invalid_title")]
    [InlineData("   ", null, "module.invalid_title")]
    [InlineData("a\0b", null, "module.invalid_title")]
    [InlineData("Valid", "a\0b", "module.invalid_description")]
    public void RejectsInvalidMetadata(string? title, string? description, string code) =>
        Assert.Equal(code, ModuleMetadata.Normalize(title, description).Error?.Code);

    [Fact]
    public void AcceptsLimitsAndRejectsLongerInput()
    {
        var title = new string('t', 200);
        var description = new string('d', 10_000);
        Assert.Equal(new ModuleMetadata(title, description), ModuleMetadata.Normalize($" {title} ", description).Value);
        Assert.Equal("module.invalid_title", ModuleMetadata.Normalize(title + "t", description).Error?.Code);
        Assert.Equal("module.invalid_description", ModuleMetadata.Normalize(title, description + "d").Error?.Code);
    }

    [Fact]
    public void FingerprintUsesNormalizedValuesAndKeepsFieldBoundaries()
    {
        var module = ModuleMetadata.Normalize("  Module  ", "").Value!;
        Assert.Equal(new ModuleMetadata("Module", null), module);
        Assert.Matches("^[A-F0-9]{64}$", module.CreationFingerprint());
        Assert.Equal(module.CreationFingerprint(), ModuleMetadata.Normalize("Module", null).Value!.CreationFingerprint());
        Assert.NotEqual(module.CreationFingerprint(), ModuleMetadata.Normalize("Module", " ").Value!.CreationFingerprint());
        Assert.NotEqual(new ModuleMetadata("ab", "c").CreationFingerprint(), new ModuleMetadata("a", "bc").CreationFingerprint());
    }

    [Fact]
    public void ManagementResponseAddsPublicationWithoutCreationIdentity()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        using var json = JsonSerializer.SerializeToDocument(new ModuleSetResponse("abc", "Module", null, 0, false), options);
        using var managed = JsonSerializer.SerializeToDocument(new ManagedModuleResponse("abc", "Module", null, 0, false, 0), options);
        using var student = JsonSerializer.SerializeToDocument(new ModuleResponse("abc", "Module", null, 0), options);
        Assert.False(json.RootElement.GetProperty("isPublished").GetBoolean());
        Assert.False(student.RootElement.TryGetProperty("isPublished", out _));
        Assert.False(student.RootElement.TryGetProperty("activityCount", out _));
        Assert.False(json.RootElement.TryGetProperty("activityCount", out _));
        Assert.Equal(0, managed.RootElement.GetProperty("activityCount").GetInt32());
        Assert.Equal("abc", managed.RootElement.GetProperty("id").GetString());
        Assert.False(json.RootElement.TryGetProperty("creationOperationId", out _));
        Assert.False(json.RootElement.TryGetProperty("creationFingerprint", out _));
    }
}
