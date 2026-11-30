using QuizBattle.Domain.Entities;

namespace QuizBattle.Application.Admin;

/// <summary>Chỉnh Xu hoặc XP. Các trường nullable để service trả lỗi có code khi thiếu. Delta âm là trừ.</summary>
public sealed record AdminAdjustmentRequest(Guid? RequestId, int? Delta, string? Note);

public sealed record CoinAdjustmentResult(int CoinBalance);

public sealed record XpAdjustmentResult(int TotalXp, int Level);

/// <summary>Những dòng cần ghi cùng thay đổi của tài khoản: luôn có nhật ký, kèm dòng sổ cái khi chỉnh Xu hoặc XP.</summary>
public sealed record AdminUserChange(AdminAction Action, CoinTransaction? CoinTransaction = null, XpAdjustment? XpAdjustment = null);
