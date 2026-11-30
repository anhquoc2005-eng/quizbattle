using QuizBattle.Application.Common;
using QuizBattle.Domain.Entities;

namespace QuizBattle.Application.Admin;

public interface IAdminRepository
{
    /// <summary>
    /// Tài khoản mới tạo trước (trùng thời điểm thì theo Id). search khớp một phần email hoặc tên, không phân biệt hoa
    /// thường, mọi ký tự đều là ký tự thường (kể cả %, _ và \); null là lấy tất cả.
    /// </summary>
    Task<PagedResult<AdminUserDto>> GetUsersAsync(string? search, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>
    /// Một thao tác ghi của admin lên một tài khoản, trong MỘT transaction: khóa cả dòng admin và dòng đích theo thứ tự Id
    /// → kiểm lại quyền admin (403 admin_revoked) → kiểm RequestId (409 duplicate_request) → tìm tài khoản đích (404) → gọi
    /// work để kiểm nghiệp vụ, sửa tài khoản và trả dòng nhật ký → lưu cả hai. work ném lỗi thì không lưu gì.
    /// </summary>
    Task ExecuteOnUserAsync(
        AdminActor actor, Guid targetUserId, Guid requestId, Func<User, AdminAction> work, CancellationToken cancellationToken);

    /// <summary>Nhật ký mới nhất trước (trùng thời điểm thì theo Id để phân trang ổn định), kèm tên admin thực hiện.</summary>
    Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken);
}
