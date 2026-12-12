using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Users;
using Xunit;

namespace Backend.Api.Tests.Core;

public sealed class UserDirectoryRequestTests
{
    [Fact]
    public void DefaultsIncludeAllStatusesAndTreatBlankSearchAsAbsent()
    {
        Assert.True(UserDirectoryRequest.TryCreate(null, null, "   ", null, null, out var query));
        Assert.Equal(1, query.Page.PageNumber);
        Assert.Equal(10, query.Page.PageSize);
        Assert.Null(query.Search);
        Assert.Null(query.Role);
        Assert.Null(query.IsActive);
    }

    [Fact]
    public void PreservesLiteralSearchAndParsesNamedFilters()
    {
        Assert.True(UserDirectoryRequest.TryCreate("2", "100", @"  DoE_%\  ", "iNsTrUcToR", "false", out var query));
        Assert.Equal(2, query.Page.PageNumber);
        Assert.Equal(100, query.Page.PageSize);
        Assert.Equal(@"DoE_%\", query.Search);
        Assert.Equal(UserRoles.Instructor, query.Role);
        Assert.False(query.IsActive);
    }

    [Theory]
    [InlineData("0", null, null, null, null)]
    [InlineData("x", null, null, null, null)]
    [InlineData(null, "0", null, null, null)]
    [InlineData(null, "101", null, null, null)]
    [InlineData("2147483647", "2", null, null, null)]
    [InlineData(null, null, "line\nbreak", null, null)]
    [InlineData(null, null, "null\0character", null, null)]
    [InlineData(null, null, null, "0", null)]
    [InlineData(null, null, null, "9", null)]
    [InlineData(null, null, null, "Owner", null)]
    [InlineData(null, null, null, "Student,Admin", null)]
    [InlineData(null, null, null, null, "1")]
    public void RejectsInvalidQueries(string? number, string? size, string? search, string? role, string? active)
    {
        Assert.False(UserDirectoryRequest.TryCreate(number, size, search, role, active, out _));
    }

    [Fact]
    public void EnforcesSearchLength()
    {
        Assert.True(UserDirectoryRequest.TryCreate(null, null, new string('x', 255), null, null, out _));
        Assert.False(UserDirectoryRequest.TryCreate(null, null, new string('x', 256), null, null, out _));
    }
}
