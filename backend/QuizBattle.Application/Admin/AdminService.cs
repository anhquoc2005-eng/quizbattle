using QuizBattle.Application.Common;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Application.Admin;

public sealed class AdminService(IAdminRepository adminRepository, TimeProvider timeProvider) : IAdminService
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

    public Task LockUserAsync(AdminActor actor, Guid targetUserId, AdminWriteRequest request, CancellationToken cancellationToken)
    {
        var requestId = RequireRequestId(request.RequestId);
        EnsureNotSelf(actor, targetUserId);

        return adminRepository.ExecuteOnUserAsync(actor, targetUserId, requestId, user =>
        {
            if (user.LockedAt is not null)
            {
                throw new ConflictException("Tài khoản đã bị khóa từ trước.", "already_locked");
            }

            var now = timeProvider.GetUtcNow();
            user.LockedAt = now;
            user.TokenVersion++;
            return NewUserAction(actor, requestId, AdminActionType.LockUser, user.Id, now);
        }, cancellationToken);
    }

    // Không cần kiểm tự nhắm mình: người gọi được tới đây chắc chắn không bị khóa nên sẽ nhận not_locked.
    public Task UnlockUserAsync(AdminActor actor, Guid targetUserId, AdminWriteRequest request, CancellationToken cancellationToken)
    {
        var requestId = RequireRequestId(request.RequestId);

        return adminRepository.ExecuteOnUserAsync(actor, targetUserId, requestId, user =>
        {
            if (user.LockedAt is null)
            {
                throw new ConflictException("Tài khoản không bị khóa.", "not_locked");
            }

            user.LockedAt = null;
            return NewUserAction(actor, requestId, AdminActionType.UnlockUser, user.Id, timeProvider.GetUtcNow());
        }, cancellationToken);
    }

    public Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        ValidatePaging(page, pageSize);
        return adminRepository.GetActionsAsync(page, pageSize, cancellationToken);
    }

    private static Guid RequireRequestId(Guid? requestId) =>
        requestId is { } id && id != Guid.Empty
            ? id
            : throw new RequestValidationException("requestId", "Thiếu mã yêu cầu.", "invalid_request_id");

    private static void EnsureNotSelf(AdminActor actor, Guid targetUserId)
    {
        if (actor.UserId == targetUserId)
        {
            throw new ConflictException("Không thể thực hiện thao tác này với chính mình.", "cannot_target_self");
        }
    }

    private static AdminAction NewUserAction(AdminActor actor, Guid requestId, AdminActionType type, Guid targetUserId, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        RequestId = requestId,
        AdminUserId = actor.UserId,
        Action = type,
        TargetUserId = targetUserId,
        CreatedAt = now,
    };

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
