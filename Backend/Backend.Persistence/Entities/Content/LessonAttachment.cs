using Backend.Persistence.Common;

namespace Backend.Persistence.Entities.Content;

public class LessonAttachment : BaseEntity, ISoftDeletable
{
    public long LessonId { get; set; }
    public long FileAssetId { get; set; }
    public Guid UploadOperationId { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public Lesson Lesson { get; set; } = null!;
    public FileAsset File { get; set; } = null!;
}
