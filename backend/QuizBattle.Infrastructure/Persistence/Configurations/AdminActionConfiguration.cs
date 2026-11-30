using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Infrastructure.Persistence.Configurations;

public sealed class AdminActionConfiguration : IEntityTypeConfiguration<AdminAction>
{
    public void Configure(EntityTypeBuilder<AdminAction> builder)
    {
        // Mỗi loại thao tác có đúng bộ cột của nó. Mọi cột bắt buộc đều ghi IS NOT NULL: CHECK của Postgres cho qua khi
        // biểu thức ra NULL, nên chỉ viết "Amount" <> 0 thì Amount NULL sẽ lọt.
        builder.ToTable("AdminActions", t => t.HasCheckConstraint(
            "CK_AdminActions_Shape",
            "(\"Action\" IN ('lock_user', 'unlock_user') AND \"TargetUserId\" IS NOT NULL AND \"TargetRoomId\" IS NULL "
            + "AND \"TargetRoomCode\" IS NULL AND \"Amount\" IS NULL AND \"Note\" IS NULL) "
            + "OR (\"Action\" = 'delete_room' AND \"TargetUserId\" IS NULL AND \"TargetRoomId\" IS NOT NULL "
            + "AND \"TargetRoomCode\" IS NOT NULL AND \"Amount\" IS NULL AND \"Note\" IS NULL) "
            + "OR (\"Action\" IN ('adjust_coins', 'adjust_xp') AND \"TargetUserId\" IS NOT NULL AND \"TargetRoomId\" IS NULL "
            + "AND \"TargetRoomCode\" IS NULL AND \"Amount\" IS NOT NULL AND \"Amount\" <> 0 AND \"Note\" IS NOT NULL)"));

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Action)
            .HasMaxLength(30)
            .HasConversion(v => v.ToCode(), s => AdminActionTypeCodes.FromCode(s));
        builder.Property(a => a.TargetRoomCode).HasMaxLength(6);
        builder.Property(a => a.Note).HasMaxLength(200);
        builder.Property(a => a.CreatedAt).HasColumnType("timestamptz");

        builder.HasIndex(a => a.RequestId).IsUnique().HasDatabaseName("IX_AdminActions_RequestId");

        // Đọc nhật ký mới nhất trước; Id để thứ tự ổn định khi trùng thời điểm.
        builder.HasIndex(a => new { a.CreatedAt, a.Id })
            .HasDatabaseName("IX_AdminActions_CreatedAt_Id")
            .IsDescending(true, true);

        // RESTRICT: Cascade làm mất nhật ký, SetNull làm mất người thực hiện. TargetUserId/TargetRoomId cố ý không có FK.
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.AdminUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
