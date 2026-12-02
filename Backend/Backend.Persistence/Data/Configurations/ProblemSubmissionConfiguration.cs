using Backend.Persistence.Entities.Judge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Persistence.Data.Configurations;

public class ProblemSubmissionConfiguration : IEntityTypeConfiguration<ProblemSubmission>
{
    public const string OneActiveSubmissionIndex = "ux_problem_submissions_one_live_active_per_user";

    public void Configure(EntityTypeBuilder<ProblemSubmission> builder)
    {
        builder.ToTable("problem_submissions", table => table.HasCheckConstraint(
            "ck_problem_submissions_live_active_lease",
            "is_deleted OR status NOT IN ('Queued', 'Running') OR " +
            "(dispatch_token IS NOT NULL AND dispatch_token <> '00000000-0000-0000-0000-000000000000' AND work_expires_at IS NOT NULL)"));

        builder.HasKey(x => x.Id);

        builder.Property(x => x.SubmittedCode)
            .IsRequired()
            .HasColumnType("text");

        // builder.Property(x => x.Language)
        //     .IsRequired()
        //     .HasMaxLength(20);

        builder.Property(x => x.Status)
            .IsRequired()
            .HasMaxLength(20)
            .HasConversion<string>();

        builder.HasIndex(x => new { x.ProblemId, x.UserId });
        builder.HasIndex(x => x.UserId);
        builder.HasIndex(x => x.UserId, OneActiveSubmissionIndex)
            .HasDatabaseName(OneActiveSubmissionIndex)
            .IsUnique()
            .HasFilter("is_deleted = false AND status IN ('Queued', 'Running')");
        builder.HasIndex(x => x.DispatchToken).IsUnique().HasFilter("dispatch_token IS NOT NULL");

        builder.HasOne(x => x.Problem)
            .WithMany(c => c.Submissions)
            .HasForeignKey(x => x.ProblemId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired(false);

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.TestResults)
            .WithOne(tr => tr.Submission)
            .HasForeignKey(tr => tr.SubmissionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
