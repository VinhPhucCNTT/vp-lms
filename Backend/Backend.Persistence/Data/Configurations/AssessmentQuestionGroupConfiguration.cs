using Backend.Persistence.Entities.Assessments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Persistence.Data.Configurations;

public class AssessmentQuestionGroupConfiguration : IEntityTypeConfiguration<AssessmentQuestionGroup>
{
    public void Configure(EntityTypeBuilder<AssessmentQuestionGroup> builder)
    {
        builder.ToTable("assessment_question_groups", table =>
        {
            table.HasCheckConstraint("ck_assessment_groups_draw_count", "draw_count > 0");
            // Keep numeric unconstrained so invalid precision is rejected before PostgreSQL can round it.
            table.HasCheckConstraint("ck_assessment_groups_points",
                "points_per_question > 0 AND points_per_question <= 999.99 AND points_per_question = round(points_per_question, 2)");
        });
        builder.HasAlternateKey(g => new { g.AssessmentId, g.Id });
        builder.HasIndex(g => new { g.AssessmentId, g.OrderIndex }).IsUnique();
        builder.HasOne(g => g.Assessment).WithMany(a => a.QuestionGroups).HasForeignKey(g => g.AssessmentId);
        builder.HasMany(g => g.Questions).WithOne(q => q.Group)
            .HasForeignKey(q => new { q.AssessmentId, q.GroupId })
            .HasPrincipalKey(g => new { g.AssessmentId, g.Id })
            .OnDelete(DeleteBehavior.ClientNoAction);
    }
}
