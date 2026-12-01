using Backend.Persistence.Common;
using Backend.Persistence.Entities.Content;

namespace Backend.Persistence.Entities.Assessments;

public class AssessmentQuestionGroup : BaseEntity, ISoftDeletable
{
    public long AssessmentId { get; set; }
    public int OrderIndex { get; set; }
    public int DrawCount { get; set; }
    public decimal PointsPerQuestion { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public Assessment Assessment { get; set; } = default!;
    public ICollection<AssessmentQuestion> Questions { get; set; } = [];
}
