namespace QuizBattle.Application.Admin;

/// <summary>Một dòng nhật ký. Action là mã snake_case (xem AdminActionTypeCodes).</summary>
public sealed record AdminActionDto(
    Guid Id,
    Guid AdminUserId,
    string AdminDisplayName,
    string Action,
    Guid? TargetUserId,
    string? TargetDisplayName,
    string? TargetRoomCode,
    int? Amount,
    string? Note,
    DateTimeOffset CreatedAt);
