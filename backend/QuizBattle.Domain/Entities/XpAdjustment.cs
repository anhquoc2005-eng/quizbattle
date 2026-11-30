namespace QuizBattle.Domain.Entities;

/// <summary>Một lần admin chỉnh XP (chỉ thêm), nguồn thứ ba của <see cref="User.TotalXp"/>. Delta âm hoặc dương.</summary>
public sealed class XpAdjustment
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public int Delta { get; set; }

    public Guid AdminActionId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
