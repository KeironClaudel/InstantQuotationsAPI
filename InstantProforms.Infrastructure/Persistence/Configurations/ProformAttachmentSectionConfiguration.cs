using InstantProforms.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InstantProforms.Infrastructure.Persistence.Configurations;

public sealed class ProformAttachmentSectionConfiguration : IEntityTypeConfiguration<ProformAttachmentSection>
{
    public void Configure(EntityTypeBuilder<ProformAttachmentSection> builder)
    {
        builder.ToTable("ProformAttachmentSections");
        builder.HasKey(s => new { s.ProformId, s.Id });
        builder.HasOne<Proform>().WithMany(p => p.AttachmentSections)
            .HasForeignKey(s => s.ProformId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(s => s.Title).IsRequired().HasMaxLength(150);
        builder.Property(s => s.Description).HasMaxLength(1500);
    }
}
