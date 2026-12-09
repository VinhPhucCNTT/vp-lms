using Backend.Persistence.Common;

namespace Backend.Persistence.Entities.Courses;

public class CourseModule : BaseEntity, ISoftDeletable
{
    public long CourseId { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }
    public int OrderIndex { get; set; }
    public bool IsPublished { get; set; } = false;
    public Guid? CreationOperationId { get; set; }
    public string? CreationFingerprint { get; set; }

    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation properties
    public Course Course { get; set; } = default!;
    public ICollection<CourseActivity> Activities { get; set; } = [];
}
