namespace QuizBattle.Domain.Enums;

/// <summary>Quyền của tài khoản. Chỉ cấp/thu bằng SQL tay, không có API; luôn đọc từ DB, không đưa vào JWT.</summary>
public enum UserRole
{
    User,
    Admin,
}

/// <summary>Chuỗi lưu trong DB và trả cho client; CHECK CK_Users_Role dùng đúng các chuỗi này.</summary>
public static class UserRoleCodes
{
    public static string ToCode(this UserRole role) => role switch
    {
        UserRole.User => "user",
        UserRole.Admin => "admin",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    public static UserRole FromCode(string code) => code switch
    {
        "user" => UserRole.User,
        "admin" => UserRole.Admin,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Mã quyền không hợp lệ."),
    };
}
