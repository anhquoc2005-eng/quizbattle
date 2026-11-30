using QuizBattle.Domain.Enums;

namespace QuizBattle.Domain.Entities;

public sealed class User
{
    public Guid Id { get; set; }

    // Luôn lưu dạng lowercase (normalize ở AuthService); DB có check constraint chặn trường hợp sót.
    public required string Email { get; set; }

    public required string PasswordHash { get; set; }

    public required string DisplayName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Tổng XP, không âm; luôn bằng tổng MatchRewards.Xp + PracticeAnswers.XpAwarded + XpAdjustments.Delta. Có thể giảm khi
    /// admin chỉnh XP. Cấp độ suy ra bằng LevelCalculator, không lưu cột.
    /// </summary>
    public int TotalXp { get; set; }

    /// <summary>Số dư Xu, không âm; luôn bằng tổng CoinTransactions của người dùng.</summary>
    public int CoinBalance { get; set; }

    public UserRole Role { get; set; }

    /// <summary>Thời điểm bị khóa; null nghĩa là không bị khóa.</summary>
    public DateTimeOffset? LockedAt { get; set; }

    /// <summary>Tăng mỗi lần khóa (mở khóa không giảm) để JWT phát hành trước đó mất hiệu lực vĩnh viễn.</summary>
    public int TokenVersion { get; set; }

    public ICollection<Room> HostedRooms { get; set; } = [];
}
