namespace QuizBattle.Application.Common;

/// <summary>
/// Ném khi đã biết người gọi là ai nhưng không cho phép thao tác (vd tài khoản bị khóa). GlobalExceptionHandler map sang 403.
/// Code (vd "ACCOUNT_LOCKED") để client phân biệt với 403 của authorization policy, vốn không có code.
/// </summary>
public sealed class ForbiddenException(string message, string code) : Exception(message)
{
    public string Code { get; } = code;
}
