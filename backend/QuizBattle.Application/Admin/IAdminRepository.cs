using QuizBattle.Application.Common;

namespace QuizBattle.Application.Admin;

public interface IAdminRepository
{
    /// <summary>
    /// Tài khoản mới tạo trước (trùng thời điểm thì theo Id). search khớp một phần email hoặc tên, không phân biệt hoa
    /// thường, mọi ký tự đều là ký tự thường (kể cả %, _ và \); null là lấy tất cả.
    /// </summary>
    Task<PagedResult<AdminUserDto>> GetUsersAsync(string? search, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Nhật ký mới nhất trước (trùng thời điểm thì theo Id để phân trang ổn định), kèm tên admin thực hiện.</summary>
    Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken);
}
