using Backend.Persistence.Entities.Judge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Persistence.Data.Configurations;

public class ProblemTestResultConfiguration : IEntityTypeConfiguration<ProblemTestResult>
{
    public void Configure(EntityTypeBuilder<ProblemTestResult> builder)
    {
        builder.ToTable("problem_test_results", table => table.HasCheckConstraint(
            "ck_problem_test_results_capture",
            "(captured_order IS NULL AND captured_visible IS NULL AND is_accepted IS NOT NULL) OR " +
            "(captured_order IS NOT NULL AND captured_visible IS NOT NULL)"));

        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.SubmissionId);
        builder.HasIndex(x => new { x.SubmissionId, x.TestCaseId }).IsUnique()
            .HasFilter("is_deleted = false AND captured_order IS NOT NULL");
        builder.HasIndex(x => new { x.SubmissionId, x.CapturedOrder }).IsUnique()
            .HasFilter("is_deleted = false AND captured_order IS NOT NULL");

        // builder.Property(x => x.Status)
        //     .IsRequired()
        //     .HasMaxLength(20);

        builder.Property(x => x.RuntimeOutput)
            .HasColumnType("text");

        builder.Property(x => x.RuntimeError)
            .HasColumnType("text");

        builder.HasOne(x => x.Submission)
            .WithMany(s => s.TestResults)
            .HasForeignKey(x => x.SubmissionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.TestCase)
            .WithMany()
            .HasForeignKey(x => x.TestCaseId)
            .OnDelete(DeleteBehavior.Restrict); // Don't cascade delete test cases
    }
}
