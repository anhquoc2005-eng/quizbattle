using QuizBattle.Application.Common;

namespace QuizBattle.Application.Admin;

/// <summary>Nghiệp vụ trang quản trị. Không kiểm role ở đây: policy "Admin" đã chặn ở cổng.</summary>
public interface IAdminService
{
    Task<PagedResult<AdminUserDto>> GetUsersAsync(string? search, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Khóa tài khoản và làm mọi token đã phát hành của nó mất hiệu lực.</summary>
    Task LockUserAsync(AdminActor actor, Guid targetUserId, AdminWriteRequest request, CancellationToken cancellationToken);

    /// <summary>Mở khóa. Không giảm TokenVersion nên token cũ vẫn vô hiệu, người dùng phải đăng nhập lại.</summary>
    Task UnlockUserAsync(AdminActor actor, Guid targetUserId, AdminWriteRequest request, CancellationToken cancellationToken);

    Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken);
}
