namespace QuizBattle.Domain.Enums;

public enum AdminActionType
{
    LockUser,
    UnlockUser,
    DeleteRoom,
    AdjustCoins,
    AdjustXp,
}

/// <summary>Chuỗi lưu trong DB và trả cho client (snake_case); CHECK CK_AdminActions_Shape dùng đúng các chuỗi này.</summary>
public static class AdminActionTypeCodes
{
    public static string ToCode(this AdminActionType action) => action switch
    {
        AdminActionType.LockUser => "lock_user",
        AdminActionType.UnlockUser => "unlock_user",
        AdminActionType.DeleteRoom => "delete_room",
        AdminActionType.AdjustCoins => "adjust_coins",
        AdminActionType.AdjustXp => "adjust_xp",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    public static AdminActionType FromCode(string code) => code switch
    {
        "lock_user" => AdminActionType.LockUser,
        "unlock_user" => AdminActionType.UnlockUser,
        "delete_room" => AdminActionType.DeleteRoom,
        "adjust_coins" => AdminActionType.AdjustCoins,
        "adjust_xp" => AdminActionType.AdjustXp,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Mã thao tác quản trị không hợp lệ."),
    };
}
