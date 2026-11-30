namespace QuizBattle.Application.Admin;

/// <summary>Một tài khoản trong danh sách quản trị. Không bao giờ có hash mật khẩu hay phiên bản token.</summary>
public sealed record AdminUserDto(
    Guid Id,
    string Email,
    string DisplayName,
    string Role,
    bool IsLocked,
    DateTimeOffset? LockedAt,
    int Level,
    int TotalXp,
    int CoinBalance,
    DateTimeOffset CreatedAt);
