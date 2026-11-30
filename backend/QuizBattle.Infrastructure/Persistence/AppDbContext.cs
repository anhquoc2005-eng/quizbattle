using Microsoft.EntityFrameworkCore;
using QuizBattle.Domain.Entities;

namespace QuizBattle.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Room> Rooms => Set<Room>();

    public DbSet<Question> Questions => Set<Question>();

    public DbSet<Player> Players => Set<Player>();

    public DbSet<Answer> Answers => Set<Answer>();

    public DbSet<MatchReward> MatchRewards => Set<MatchReward>();

    public DbSet<CoinTransaction> CoinTransactions => Set<CoinTransaction>();

    public DbSet<AvatarItem> AvatarItems => Set<AvatarItem>();

    public DbSet<UserAvatarItem> UserAvatarItems => Set<UserAvatarItem>();

    public DbSet<UserAvatar> UserAvatars => Set<UserAvatar>();

    public DbSet<AiUsage> AiUsages => Set<AiUsage>();

    public DbSet<PracticeSession> PracticeSessions => Set<PracticeSession>();

    public DbSet<PracticeAnswer> PracticeAnswers => Set<PracticeAnswer>();

    public DbSet<PracticeXpDaily> PracticeXpDailies => Set<PracticeXpDaily>();

    public DbSet<AdminAction> AdminActions => Set<AdminAction>();

    public DbSet<XpAdjustment> XpAdjustments => Set<XpAdjustment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Mỗi entity có một lớp cấu hình riêng (IEntityTypeConfiguration) trong project này.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
