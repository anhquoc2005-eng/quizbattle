using QuizBattle.Application.Common;
using QuizBattle.Domain;
using QuizBattle.Domain.AiQuota;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Application.Admin;

public sealed class AdminService(IAdminRepository adminRepository, TimeProvider timeProvider) : IAdminService
{
    public const int MaxPageSize = 50;
    public const int MaxSearchLength = 100;
    public const int MaxAdjustment = 10_000;
    public const int MinNoteLength = 3;
    public const int MaxNoteLength = 200;

    public Task<AdminStatsDto> GetStatsAsync(CancellationToken cancellationToken)
    {
        var today = VietnamDay.DayOf(timeProvider.GetUtcNow());

        // NextResetAt(ngày) là 00:00 giờ VN của ngày kế tiếp. Đổi sang UTC vì Npgsql chỉ nhận offset 0 cho timestamptz.
        var window = new AdminStatsWindow(
            today,
            TodayStart: VietnamDay.NextResetAt(today.AddDays(-1)).ToUniversalTime(),
            TodayEnd: VietnamDay.NextResetAt(today).ToUniversalTime(),
            Last7DaysStart: VietnamDay.NextResetAt(today.AddDays(-7)).ToUniversalTime());
        return adminRepository.GetStatsAsync(window, cancellationToken);
    }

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
            return new AdminUserChange(NewUserAction(actor, requestId, AdminActionType.LockUser, user.Id, now));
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
            return new AdminUserChange(NewUserAction(actor, requestId, AdminActionType.UnlockUser, user.Id, timeProvider.GetUtcNow()));
        }, cancellationToken);
    }

    public async Task<CoinAdjustmentResult> AdjustCoinsAsync(
        AdminActor actor, Guid targetUserId, AdminAdjustmentRequest request, CancellationToken cancellationToken)
    {
        var (requestId, delta, note) = ValidateAdjustment(actor, targetUserId, request);

        var updated = await adminRepository.ExecuteOnUserAsync(actor, targetUserId, requestId, user =>
        {
            user.CoinBalance = ApplyDelta(user.CoinBalance, delta, "Người dùng không đủ Xu để trừ.", "insufficient_balance");
            var action = NewAdjustmentAction(actor, requestId, AdminActionType.AdjustCoins, user.Id, delta, note);
            return new AdminUserChange(action, CoinTransaction: new CoinTransaction
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Amount = delta,
                Reason = CoinTransactionReason.AdminAdjustment,
                AdminActionId = action.Id,
                CreatedAt = action.CreatedAt,
            });
        }, cancellationToken);

        return new CoinAdjustmentResult(updated.CoinBalance);
    }

    public async Task<XpAdjustmentResult> AdjustXpAsync(
        AdminActor actor, Guid targetUserId, AdminAdjustmentRequest request, CancellationToken cancellationToken)
    {
        var (requestId, delta, note) = ValidateAdjustment(actor, targetUserId, request);

        var updated = await adminRepository.ExecuteOnUserAsync(actor, targetUserId, requestId, user =>
        {
            user.TotalXp = ApplyDelta(user.TotalXp, delta, "Người dùng không đủ XP để trừ.", "insufficient_xp");
            var action = NewAdjustmentAction(actor, requestId, AdminActionType.AdjustXp, user.Id, delta, note);
            return new AdminUserChange(action, XpAdjustment: new XpAdjustment
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Delta = delta,
                AdminActionId = action.Id,
                CreatedAt = action.CreatedAt,
            });
        }, cancellationToken);

        return new XpAdjustmentResult(updated.TotalXp, LevelCalculator.FromXp(updated.TotalXp));
    }

    public async Task<AdminRoomDto> GetRoomAsync(string code, CancellationToken cancellationToken) =>
        await adminRepository.FindRoomAsync(code.ToUpperInvariant(), cancellationToken)
        ?? throw new NotFoundException("Không tìm thấy phòng.", "room_not_found");

    public async Task<AdminRoomDeletion> DeleteRoomAsync(
        AdminActor actor, string code, Guid? requestId, CancellationToken cancellationToken)
    {
        var validRequestId = RequireRequestId(requestId);

        var deleted = await adminRepository.DeleteRoomAsync(actor, code.ToUpperInvariant(), validRequestId, room =>
            room.Status == RoomStatus.InProgress
                ? throw new ConflictException("Không thể xóa phòng đang diễn ra trận đấu.", "room_live")
                : new AdminAction
                {
                    Id = Guid.NewGuid(),
                    RequestId = validRequestId,
                    AdminUserId = actor.UserId,
                    Action = AdminActionType.DeleteRoom,
                    TargetRoomId = room.Id,
                    TargetRoomCode = room.Code,
                    CreatedAt = timeProvider.GetUtcNow(),
                }, cancellationToken);

        return new AdminRoomDeletion(deleted.Code, deleted.Status == RoomStatus.Lobby);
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

    private static (Guid RequestId, int Delta, string Note) ValidateAdjustment(
        AdminActor actor, Guid targetUserId, AdminAdjustmentRequest request)
    {
        var requestId = RequireRequestId(request.RequestId);

        // So thẳng hai biên, không dùng Math.Abs: Math.Abs(int.MinValue) ném OverflowException và thành lỗi 500.
        if (request.Delta is not { } delta || delta is 0 or < -MaxAdjustment or > MaxAdjustment)
        {
            throw new RequestValidationException("delta", $"Số lượng phải khác 0 và trong khoảng từ -{MaxAdjustment} đến {MaxAdjustment}.", "invalid_delta");
        }

        var note = request.Note?.Trim() ?? "";
        if (note.Length is < MinNoteLength or > MaxNoteLength || note.Contains('\0')) // Postgres không lưu được ký tự NUL
        {
            throw new RequestValidationException("note", $"Ghi chú phải có {MinNoteLength}-{MaxNoteLength} ký tự và không chứa ký tự không hợp lệ.", "invalid_note");
        }

        EnsureNotSelf(actor, targetUserId);
        return (requestId, delta, note);
    }

    private static int ApplyDelta(int current, int delta, string insufficientMessage, string insufficientCode)
    {
        var result = (long)current + delta; // cộng bằng long để số dư sát int.MaxValue không tràn thành số âm
        return result switch
        {
            < 0 => throw new ConflictException(insufficientMessage, insufficientCode),
            > int.MaxValue => throw new ConflictException("Kết quả vượt giới hạn cho phép.", "amount_overflow"),
            _ => (int)result,
        };
    }

    private AdminAction NewAdjustmentAction(
        AdminActor actor, Guid requestId, AdminActionType type, Guid targetUserId, int delta, string note)
    {
        var action = NewUserAction(actor, requestId, type, targetUserId, timeProvider.GetUtcNow());
        action.Amount = delta;
        action.Note = note;
        return action;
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
