using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Sqids;

namespace Backend.Api.Tests.Core;

public sealed class DepartmentContractTests
{
    [Fact]
    public void NormalizationPreservesDisplayAndCountsUnicodeScalars()
    {
        Assert.Equal("École  Centrale", DepartmentMetadata.NormalizeName("  École  Centrale\u2003"));
        var astral = string.Concat(Enumerable.Repeat("𐐀", 200));
        Assert.Equal(astral, DepartmentMetadata.NormalizeName(astral));
        Assert.Null(DepartmentMetadata.NormalizeName(astral + "a"));
        Assert.Null(DepartmentMetadata.NormalizeName(null));
        Assert.Null(DepartmentMetadata.NormalizeName("   "));
        Assert.Null(DepartmentMetadata.NormalizeName(" Test\u0000 "));
        Assert.Null(DepartmentMetadata.NormalizeName("\tTest"));
        Assert.Null(DepartmentMetadata.NormalizeName("Test\u0085"));
    }

    [Fact]
    public void DepartmentFormDistinguishesMissingClearAndMalformedValues()
    {
        var sqids = new SqidsEncoder<long>();
        var id = sqids.Encode(42);
        Assert.True(CourseDepartmentField.TryRead(new FormCollection(new Dictionary<string, StringValues>()), sqids, out var omitted));
        Assert.False(omitted.Supplied);
        Assert.True(CourseDepartmentField.TryRead(Form(""), sqids, out var clear));
        Assert.Equal(new CourseDepartmentField(true, null), clear);
        Assert.True(CourseDepartmentField.TryRead(Form(id), sqids, out var assign));
        Assert.Equal(new CourseDepartmentField(true, 42), assign);
        foreach (var invalid in new StringValues[] { " ", "??", sqids.Encode(0), sqids.Encode(1, 2), new[] { id, "" } })
            Assert.False(CourseDepartmentField.TryRead(Form(invalid), sqids, out _));
    }

    [Fact]
    public void CourseDepartmentIsNullableAndUnavailableRemainsIdOnly()
    {
        var detail = new CourseDetailResponse("course", "instructor", "First", "Last", null, "Course", "", 0, false);
        Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement(detail, JsonSerializerOptions.Web)
            .GetProperty("department").ValueKind);
        var attached = JsonSerializer.SerializeToElement(detail with { Department = new("dept", "Science") }, JsonSerializerOptions.Web);
        Assert.Equal("""{"id":"dept","name":"Science"}""", attached.GetProperty("department").GetRawText());
        var unavailable = JsonSerializer.Serialize(new StudentCourseResponse(null, null, new("course")), JsonSerializerOptions.Web);
        Assert.Equal("""{"unavailable":{"id":"course"}}""", unavailable);
    }

    [Fact]
    public void AssociationAloneIsMetadataAndCannotBeCombinedWithEnrollment()
    {
        var clear = new CoursePatchRequest(null, null, null, new(true, null));
        Assert.Null(CourseMetadata.ValidatePatchFields(clear));
        Assert.Equal("course.separate_enrollment", CourseMetadata.ValidatePatchFields(clear with { EnrollmentOpen = true })?.Code);
        Assert.Equal("course.no_changes", CourseMetadata.ValidatePatchFields(clear with { Department = default })?.Code);
    }
    private static FormCollection Form(StringValues value) => new(new Dictionary<string, StringValues> { ["departmentId"] = value });
}
