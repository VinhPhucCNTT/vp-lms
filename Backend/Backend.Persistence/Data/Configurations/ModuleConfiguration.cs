using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Persistence.Data.Configurations;

public class ModuleConfiguration : IEntityTypeConfiguration<CourseModule>
{
    public void Configure(EntityTypeBuilder<CourseModule> builder)
    {
        builder.ToTable("modules");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(x => x.Description)
            .HasColumnType("text");

        builder.HasIndex(x => new { x.CourseId, x.OrderIndex })
            .HasFilter("is_deleted = false")
            .IsUnique();

        builder.Property(x => x.CreationFingerprint).HasMaxLength(64);

        // A deleted module still reserves its creation operation ID.
        builder.HasIndex(x => new { x.CourseId, x.CreationOperationId })
            .HasFilter("creation_operation_id IS NOT NULL")
            .IsUnique();

        builder.HasMany(x => x.Activities)
            .WithOne(r => r.Module)
            .HasForeignKey(r => r.ModuleId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired(false);
    }
}
