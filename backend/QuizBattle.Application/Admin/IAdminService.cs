using QuizBattle.Application.Common;

namespace QuizBattle.Application.Admin;

/// <summary>Nghiệp vụ trang quản trị. Không kiểm role ở đây: policy "Admin" đã chặn ở cổng.</summary>
public interface IAdminService
{
    Task<PagedResult<AdminUserDto>> GetUsersAsync(string? search, int page, int pageSize, CancellationToken cancellationToken);

    Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken);
}
