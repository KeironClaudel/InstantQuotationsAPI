namespace InstantProforms.Domain.Entities;

public sealed class ProformAttachmentSection
{
    public Guid ProformId { get; set; }
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool KeepOriginalResolution { get; set; }
}
