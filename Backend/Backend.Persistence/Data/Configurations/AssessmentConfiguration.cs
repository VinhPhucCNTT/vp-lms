using Backend.Persistence.Entities.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Persistence.Data.Configurations;

public class AssessmentConfiguration : IEntityTypeConfiguration<Assessment>
{
    public void Configure(EntityTypeBuilder<Assessment> builder)
    {
        builder.ToTable("assessments", table => table.HasCheckConstraint(
            "ck_assessments_one_access_credential", "access_password IS NULL OR access_password_hash IS NULL"));

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Description)
            .HasColumnType("text");

        builder.HasOne(x => x.Activity)
            .WithOne(r => r.Assessment)
            .HasForeignKey<Assessment>(x => x.ActivityId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Questions)
            .WithOne(q => q.Assessment)
            .HasForeignKey(q => q.AssessmentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Attempts)
            .WithOne(a => a.Assessment)
            .HasForeignKey(a => a.AssessmentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
