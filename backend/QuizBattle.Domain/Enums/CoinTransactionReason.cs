namespace QuizBattle.Domain.Enums;

public enum CoinTransactionReason
{
    MatchReward,

    // Mua đồ nhân vật trong cửa hàng (Amount âm).
    ShopPurchase,

    // Admin chỉnh tay (Amount âm hoặc dương), luôn gắn một AdminAction.
    AdminAdjustment,
}
