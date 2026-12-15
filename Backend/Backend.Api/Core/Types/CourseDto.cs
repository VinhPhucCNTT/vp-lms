using System.Text.Json.Serialization;

namespace Backend.Api.Core.Types;

public record CourseResponse(
    string Id,
    string InstructorId,
    string Title,
    string Description,
    string? BackgroundFileId
) : IEntityResponse;

public record CourseRecentResponse(
    string CourseId,
    string CourseName,
    string? BackgroundFileId,
    DateTime LastAccessedAt
);

public record CourseDetailResponse(
    string Id,
    string InstructorId,
    string InstructorFirstName,
    string InstructorLastName,
    string? BackgroundFileId,
    // string Code,
    string Title,
    string? Description,
    int EnrollmentCount,
    bool EnrollmentOpen
) : IEntityResponse
{
    public DepartmentSummary? Department { get; init; }
}

public record StudentCourseResponse(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CourseDetailResponse? Info,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CourseProgress? Progress,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UnavailableCourse? Unavailable = null
);

public record UnavailableCourse(string Id);

public record InstructorCourseResponse(
    CourseDetailResponse Info,
    bool IsPublished
);

public record ExploreCourseResponse(
    List<CourseDetailResponse> Featured,
    Dictionary<string, List<CourseDetailResponse>> ByDepartment,
    List<CourseDetailResponse> Recent,
    List<CourseDetailResponse> WithoutDepartment
);

public record CourseProgress(
    int Completed,
    int Total
);

public record CourseQueryRequest(
    int PageNumber = 1,
    int PageSize = 10,
    string? Title = null,
    string? InstructorFirstName = null,
    string? InstructorLastName = null,
    bool? EnrollmentOpen = null
);

public class CourseForm
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public bool? EnrollmentOpen { get; set; }
    public string? DepartmentId { get; set; }
    public IFormFile? BackgroundFile { get; set; }
}

public record CoursePatchRequest(
    string? Title,
    string? Description,
    bool? EnrollmentOpen,
    CourseDepartmentField Department
);

public readonly record struct CourseDepartmentField(bool Supplied, long? Id)
{
    public static bool TryRead(IFormCollection form, Sqids.SqidsEncoder<long> sqids, out CourseDepartmentField field)
    {
        field = default;
        if (!form.TryGetValue("departmentId", out var values))
            return true;
        if (values.Count != 1)
            return false;
        if (values[0] == "")
        {
            field = new(true, null);
            return true;
        }
        if (values[0] is not string value || !Backend.Api.Core.Common.DepartmentMetadata.TryDecode(value, sqids, out var id))
            return false;
        field = new(true, id);
        return true;
    }
}

public record CourseSetResponse(
    string Id,
    string InstructorId,
    // string Code,
    string Title,
    string? Description,
    bool IsPublished,
    bool EnrollmentOpen,
    string? BackgroundFileId
) : IEntityResponse
{
    public DepartmentSummary? Department { get; init; }
}
