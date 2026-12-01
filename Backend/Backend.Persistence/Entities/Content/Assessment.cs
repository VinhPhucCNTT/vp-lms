using System.Text.Json.Serialization;
using Backend.Persistence.Common;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Courses;

namespace Backend.Persistence.Entities.Content;

public class Assessment : BaseEntity, ISoftDeletable
{
    public long ActivityId { get; set; }

    public string Description { get; set; } = "";
    public double TimeLimitMinutes { get; set; }
    public int MaxAttempts { get; set; } = 1;

    public DateTime? AvailableFrom { get; set; }
    public DateTime? AvailableUntil { get; set; }

    public bool ShowResults { get; set; } = true;
    // Populated only by versions that predate the one-time credential conversion.
    [JsonIgnore]
    public string? AccessPassword { get; set; }
    [JsonIgnore]
    public string? AccessPasswordHash { get; set; }

    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation properties
    public CourseActivity Activity { get; set; } = default!;
    public ICollection<AssessmentQuestion> Questions { get; set; } = [];
    public ICollection<AssessmentQuestionGroup> QuestionGroups { get; set; } = [];
    public ICollection<AssessmentAttempt> Attempts { get; set; } = [];
}
