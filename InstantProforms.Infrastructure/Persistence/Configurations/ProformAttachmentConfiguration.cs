using InstantProforms.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InstantProforms.Infrastructure.Persistence.Configurations;

public sealed class ProformAttachmentConfiguration : IEntityTypeConfiguration<ProformAttachment>
{
    public void Configure(EntityTypeBuilder<ProformAttachment> builder)
    {
        builder.ToTable("ProformAttachments");
        builder.HasKey(a => a.Id);
        builder.HasOne(a => a.Section).WithMany()
            .HasForeignKey(a => new { a.ProformId, a.SectionId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => a.ProformId);
        builder.Property(a => a.Title).IsRequired().HasMaxLength(150);
        builder.Property(a => a.Description).HasMaxLength(1500);
        builder.HasOne<Proform>().WithMany(p => p.Attachments).HasForeignKey(a => a.ProformId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(a => a.StoredFile).WithOne().HasForeignKey<ProformAttachment>(a => a.StoredFileId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
