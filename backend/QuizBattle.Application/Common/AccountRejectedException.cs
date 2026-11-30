namespace QuizBattle.Application.Common;

/// <summary>
/// Ném trong luồng SignalR khi tài khoản bị khóa, không tồn tại hoặc token thuộc phiên bản cũ. Tách khỏi UnauthorizedException
/// để GameHubExceptionFilter trả thêm HubException với mã cố định <see cref="Code"/> cho client nhận ra.
/// </summary>
public sealed class AccountRejectedException(string message) : Exception(message)
{
    public const string Code = "ACCOUNT_REJECTED";
}
