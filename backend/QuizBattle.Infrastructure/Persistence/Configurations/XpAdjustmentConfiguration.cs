using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuizBattle.Domain.Entities;

namespace QuizBattle.Infrastructure.Persistence.Configurations;

public sealed class XpAdjustmentConfiguration : IEntityTypeConfiguration<XpAdjustment>
{
    public void Configure(EntityTypeBuilder<XpAdjustment> builder)
    {
        builder.ToTable("XpAdjustments", t => t.HasCheckConstraint("CK_XpAdjustments_Delta_NonZero", "\"Delta\" <> 0"));

        builder.HasKey(x => x.Id);

        builder.Property(x => x.CreatedAt).HasColumnType("timestamptz");

        builder.HasIndex(x => x.UserId);

        // Mỗi thao tác chỉnh XP sinh đúng một dòng.
        builder.HasIndex(x => x.AdminActionId).IsUnique();

        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AdminAction>().WithMany().HasForeignKey(x => x.AdminActionId).OnDelete(DeleteBehavior.Restrict);
    }
}
