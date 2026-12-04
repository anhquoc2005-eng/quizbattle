using QuizBattle.Domain.Enums;

namespace QuizBattle.Domain.Entities;

/// <summary>
/// Nhật ký thao tác ghi của admin, chỉ thêm, ghi cùng transaction với thao tác. Đối tượng đích không có FK để xóa phòng
/// hay tài khoản không làm mất nhật ký; RoomCode là bản sao để đọc được sau khi phòng đã xóa.
/// </summary>
public sealed class AdminAction
{
    public Guid Id { get; set; }

    /// <summary>Mã do client sinh cho mỗi lần mở hộp thoại; unique để một yêu cầu không được áp dụng hai lần.</summary>
    public Guid RequestId { get; set; }

    public Guid AdminUserId { get; set; }

    public AdminActionType Action { get; set; }

    public Guid? TargetUserId { get; set; }

    public Guid? TargetRoomId { get; set; }

    public string? TargetRoomCode { get; set; }

    /// <summary>Số Xu/XP đã chỉnh (âm hoặc dương); chỉ có ở AdjustCoins và AdjustXp.</summary>
    public int? Amount { get; set; }

    /// <summary>Ghi chú bắt buộc khi chỉnh Xu/XP; các thao tác khác để null.</summary>
    public string? Note { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
