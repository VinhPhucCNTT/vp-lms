using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sqids;

namespace Backend.Api.Core.Common;

internal static class DepartmentMetadata
{
    internal const int MaxNameLength = 200;
    internal const string CourseForeignKey = "fk_courses_departments_department_id";
    internal static readonly Error InvalidName = new("department.invalid_name", "Enter a department name of 1 to 200 characters without control characters.");
    internal static readonly Error InvalidId = new("department.invalid_id", "Supply one valid department ID.");
    internal static readonly Error StaleSelection = new("course.department_unavailable", "The selected department is no longer available. Refresh the department list and choose again.");

    internal static string? NormalizeName(string? input)
    {
        if (input is null || input.Any(char.IsControl))
            return null;

        var name = input.Trim();
        return name.EnumerateRunes().Count() is > 0 and <= MaxNameLength ? name : null;
    }

    internal static bool TryDecode(string value, SqidsEncoder<long> sqids, out long id)
    {
        var decoded = value.Length <= 64 ? sqids.Decode(value) : [];
        id = decoded.Count == 1 ? decoded[0] : 0;
        return id > 0 && sqids.Encode(id) == value;
    }

    internal static bool IsConstraintViolation(Exception error, string state, string constraint)
        => (error is DbUpdateException ? error.InnerException : error) is PostgresException postgres &&
            postgres.SqlState == state && postgres.ConstraintName == constraint;
}
