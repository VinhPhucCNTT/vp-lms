using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;

namespace Backend.Api.Tests.Core;

public sealed class InstructorCourseContractTests
{
    [Fact]
    public void ValidationBoundsAllowOptionalDescriptionAndRejectEmptyOrOverlongTitle()
    {
        Assert.Null(CourseMetadata.Validate(null, ""));
        Assert.Null(CourseMetadata.Validate(new string('a', 200), new string('b', 10_000)));
        Assert.Equal("course.invalid_title", CourseMetadata.Validate("", null)?.Code);
        Assert.Equal("course.invalid_title", CourseMetadata.Validate(new string('a', 201), null)?.Code);
        Assert.Equal("course.invalid_description", CourseMetadata.Validate("Course", new string('b', 10_001))?.Code);
    }

    [Fact]
    public void ManagementAndUnavailableContractsKeepExactIdsAndIndependentFlags()
    {
        var course = new CourseSetResponse("CourseSqid", "InstructorSqid", "Title", "", false, true, null);
        var body = JsonSerializer.SerializeToElement(course, JsonSerializerOptions.Web);
        Assert.Equal("CourseSqid", body.GetProperty("id").GetString());
        Assert.Equal("InstructorSqid", body.GetProperty("instructorId").GetString());
        Assert.False(body.GetProperty("isPublished").GetBoolean());
        Assert.True(body.GetProperty("enrollmentOpen").GetBoolean());
        Assert.False(body.TryGetProperty("creatorId", out _));

        var unavailable = JsonSerializer.SerializeToElement(
            new StudentCourseResponse(null, null, new UnavailableCourse(course.Id)), JsonSerializerOptions.Web);
        Assert.Equal(course.Id, unavailable.GetProperty("unavailable").GetProperty("id").GetString());
        Assert.False(unavailable.TryGetProperty("info", out _));
        Assert.False(unavailable.TryGetProperty("progress", out _));
    }
}
