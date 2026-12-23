using InstantProforms.Domain.Common;

namespace InstantProforms.Domain.Entities;

public sealed class ProformAttachment : BaseAuditableEntity
{
    public Guid ProformId { get; set; }
    public Guid? SectionId { get; set; }
    public ProformAttachmentSection? Section { get; set; }
    public bool KeepOriginalResolution => Section?.KeepOriginalResolution == true;
    public Guid StoredFileId { get; set; }
    public StoredFile StoredFile { get; set; } = null!;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int SortOrder { get; set; }
}
