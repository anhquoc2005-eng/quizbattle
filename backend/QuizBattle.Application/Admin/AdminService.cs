using QuizBattle.Application.Common;

namespace QuizBattle.Application.Admin;

public sealed class AdminService(IAdminRepository adminRepository) : IAdminService
{
    public const int MaxPageSize = 50;
    public const int MaxSearchLength = 100;

    public Task<PagedResult<AdminUserDto>> GetUsersAsync(string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        ValidatePaging(page, pageSize);

        var term = search?.Trim();
        // Postgres không lưu được ký tự NUL trong text: không chặn ở đây thì thành lỗi 500.
        if (term is not null && (term.Length > MaxSearchLength || term.Contains('\0')))
        {
            throw new RequestValidationException("search", $"Từ khóa tối đa {MaxSearchLength} ký tự và không chứa ký tự không hợp lệ.", "invalid_search");
        }

        return adminRepository.GetUsersAsync(string.IsNullOrEmpty(term) ? null : term, page, pageSize, cancellationToken);
    }

    public Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        ValidatePaging(page, pageSize);
        return adminRepository.GetActionsAsync(page, pageSize, cancellationToken);
    }

    private static void ValidatePaging(int page, int pageSize)
    {
        if (pageSize is < 1 or > MaxPageSize)
        {
            throw new RequestValidationException("pageSize", $"pageSize phải từ 1 đến {MaxPageSize}.", "invalid_page");
        }

        // Nhân bằng long: (page - 1) * pageSize tràn int sẽ thành OFFSET âm và Postgres báo lỗi 500.
        if (page < 1 || (page - 1L) * pageSize > int.MaxValue)
        {
            throw new RequestValidationException("page", "page không hợp lệ.", "invalid_page");
        }
    }
}
