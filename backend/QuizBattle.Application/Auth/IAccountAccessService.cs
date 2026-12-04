using QuizBattle.Domain.Enums;

namespace QuizBattle.Application.Auth;

/// <summary>Trạng thái tài khoản đọc từ DB cho mỗi lần kiểm quyền.</summary>
public sealed record AccountAccess(DateTimeOffset? LockedAt, int TokenVersion, UserRole Role)
{
    /// <summary>Nơi duy nhất quyết định một token còn dùng được hay không (REST và SignalR cùng dùng).</summary>
    public bool Accepts(int tokenVersion) => LockedAt is null && TokenVersion == tokenVersion;
}

public interface IAccountAccessService
{
    /// <summary>
    /// Đọc tài khoản từ DB (không cache, để khóa và thu quyền có hiệu lực ngay). Trả null nếu tài khoản không tồn tại,
    /// đang bị khóa hoặc token thuộc phiên bản cũ.
    /// </summary>
    Task<AccountAccess?> GetAccessAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken);

    /// <summary>Như <see cref="GetAccessAsync"/> nhưng ném AccountRejectedException khi không còn quyền truy cập.</summary>
    Task EnsureActiveAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken);
}
