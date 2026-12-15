using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Persistence.Data.Configurations;

public class DepartmentConfiguration : IEntityTypeConfiguration<Department>
{
    public const string NameIndex = "ux_departments_name";

    public void Configure(EntityTypeBuilder<Department> builder)
    {
        builder.Property(department => department.Name).UseCollation("department_name_ci");
        builder.HasIndex(department => department.Name).IsUnique().HasDatabaseName(NameIndex);
    }
}
