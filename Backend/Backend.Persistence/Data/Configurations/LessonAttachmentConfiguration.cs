using Backend.Persistence.Entities.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Persistence.Data.Configurations;

public class LessonAttachmentConfiguration : IEntityTypeConfiguration<LessonAttachment>
{
    public void Configure(EntityTypeBuilder<LessonAttachment> builder)
    {
        builder.ToTable("lesson_attachments", table => table.HasCheckConstraint(
            "ck_lesson_attachments_upload_operation", "upload_operation_id <> '00000000-0000-0000-0000-000000000000'"));
        builder.HasKey(attachment => attachment.Id);

        // Identity stays reserved after removal. Alternate keys create unfiltered unique constraints
        // rather than passing through AppDbContext's live-only unique-index convention.
        builder.HasAlternateKey(attachment => attachment.FileAssetId);
        builder.HasAlternateKey(attachment => new { attachment.LessonId, attachment.UploadOperationId });
        builder.HasOne(attachment => attachment.Lesson).WithMany(lesson => lesson.Attachments)
            .HasForeignKey(attachment => attachment.LessonId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(attachment => attachment.File).WithMany()
            .HasForeignKey(attachment => attachment.FileAssetId).OnDelete(DeleteBehavior.Restrict);
    }
}
