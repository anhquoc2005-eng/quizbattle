using QuizBattle.Application.Common;

namespace QuizBattle.Application.Admin;

public interface IAdminRepository
{
    /// <summary>Nhật ký mới nhất trước (trùng thời điểm thì theo Id để phân trang ổn định), kèm tên admin thực hiện.</summary>
    Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken);
}
