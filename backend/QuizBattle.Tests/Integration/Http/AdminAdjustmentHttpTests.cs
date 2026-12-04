using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;
using QuizBattle.Tests.TestHelpers;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Chỉnh Xu/XP qua HTTP: quyền, kiểm đầu vào (gồm biên của int) và luật số dư. Mọi luật đều thử cho cả hai loại.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminAdjustmentHttpTests(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    private const string Coins = "coin-adjustments";
    private const string Xp = "xp-adjustments";
    private const string ValidNote = "Bù sự cố";

    private static readonly string[] Kinds = [Coins, Xp];

    // ---- Quyền ----

    [RequiresDatabaseFact]
    public async Task CoinsAndXp_Anonymous401_User403_Admin200()
    {
        var target = await SeedUserAsync();
        var (_, user) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            await AssertProblemAsync(await PostAsync(Factory.CreateClient(), target.Id, kind, 10), HttpStatusCode.Unauthorized);
            Assert.Null(CodeOf(await AssertProblemAsync(await PostAsync(user, target.Id, kind, 10), HttpStatusCode.Forbidden)));
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, target.Id, kind, 10)).StatusCode);
        }

        await AssertBalancesAsync(target, coins: 10, xp: 10);
    }

    [RequiresDatabaseFact]
    public async Task Self_LockCoinsXp_Returns409CannotTargetSelf()
    {
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var requestId = Guid.NewGuid();

        foreach (var kind in Kinds)
        {
            var problem = await AssertProblemAsync(await PostAsync(admin, adminId, kind, 10, requestId: requestId), HttpStatusCode.Conflict);
            Assert.True(CodeOf(problem) == "cannot_target_self", $"{kind}: nhận {CodeOf(problem)}");
        }

        var lockResponse = await admin.PostAsJsonAsync($"/api/admin/users/{adminId}/lock", new { requestId });
        Assert.Equal("cannot_target_self", CodeOf(await AssertProblemAsync(lockResponse, HttpStatusCode.Conflict)));
        await using var db = Fixture.CreateContext();
        Assert.False(await db.AdminActions.AnyAsync(a => a.AdminUserId == adminId));
    }

    [RequiresDatabaseFact]
    public async Task UnknownUser_Returns404()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            var problem = await AssertProblemAsync(await PostAsync(admin, Guid.NewGuid(), kind, 10), HttpStatusCode.NotFound);
            Assert.Equal("user_not_found", CodeOf(problem));
        }
    }

    // ---- Đầu vào ----

    [RequiresDatabaseFact]
    public async Task InvalidDelta_Returns400()
    {
        // Số dư đủ lớn để mọi delta âm dưới đây chỉ có thể bị từ chối vì chính delta, không phải vì thiếu số dư.
        var target = await SeedUserAsync(coins: 50_000, xp: 50_000);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            // int.MinValue: phủ định hay Math.Abs đều tràn, dễ thành 500 hoặc lọt qua phép kiểm |delta|.
            foreach (var delta in new int?[] { null, 0, 10_001, -10_001, int.MaxValue, int.MinValue, int.MinValue + 1 })
            {
                var response = await PostAsync(admin, target.Id, kind, delta);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{kind}, delta = {delta}: nhận {(int)response.StatusCode}");
                Assert.Equal("invalid_delta", CodeOf(await AssertProblemAsync(response, HttpStatusCode.BadRequest)));
            }
        }

        await AssertBalancesAsync(target, coins: 50_000, xp: 50_000);
        Assert.Equal(0, await CountActionsAsync(target));
    }

    [RequiresDatabaseFact]
    public async Task BoundaryDelta_PlusMinus10000_Accepted()
    {
        var target = await SeedUserAsync();
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, target.Id, kind, 10_000)).StatusCode);
        }

        await AssertBalancesAsync(target, coins: 10_000, xp: 10_000);

        foreach (var kind in Kinds)
        {
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, target.Id, kind, -10_000)).StatusCode); // về đúng 0
        }

        await AssertBalancesAsync(target, coins: 0, xp: 0);
    }

    [RequiresDatabaseFact]
    public async Task InvalidNote_Returns400()
    {
        var target = await SeedUserAsync();
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            foreach (var note in new[] { null, "", "ab", "      ", "  ab  ", new string('a', 201), "abc\0def" })
            {
                var response = await PostAsync(admin, target.Id, kind, 10, note);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{kind}, ghi chú dài {note?.Length}: nhận {(int)response.StatusCode}");
                Assert.Equal("invalid_note", CodeOf(await AssertProblemAsync(response, HttpStatusCode.BadRequest)));
            }
        }

        Assert.Equal(0, await CountActionsAsync(target));
    }

    [RequiresDatabaseFact]
    public async Task BoundaryNote_3And200_AcceptedAndTrimmed()
    {
        var target = await SeedUserAsync();
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            foreach (var note in new[] { "abc", new string('ữ', 200) })
            {
                var requestId = Guid.NewGuid();
                Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, target.Id, kind, 1, $"  {note}  ", requestId)).StatusCode);

                await using var db = Fixture.CreateContext();
                Assert.Equal(note, (await db.AdminActions.AsNoTracking().SingleAsync(a => a.RequestId == requestId)).Note);
            }
        }
    }

    [RequiresDatabaseFact]
    public async Task MissingOrEmptyRequestId_Returns400()
    {
        var target = await SeedUserAsync();
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            foreach (var body in new object[] { new { delta = 10, note = ValidNote }, new { requestId = Guid.Empty, delta = 10, note = ValidNote } })
            {
                var response = await admin.PostAsJsonAsync($"/api/admin/users/{target.Id}/{kind}", body);
                Assert.Equal("invalid_request_id", CodeOf(await AssertProblemAsync(response, HttpStatusCode.BadRequest)));
            }
        }

        Assert.Equal(0, await CountActionsAsync(target));
    }

    // ---- Luật số dư ----

    [RequiresDatabaseFact]
    public Task CoinsBelowZero_Returns409WithoutChangeOrAction() => BelowZeroAsync(Coins, "insufficient_balance");

    [RequiresDatabaseFact]
    public Task XpBelowZero_Returns409WithoutChangeOrAction() => BelowZeroAsync(Xp, "insufficient_xp");

    private async Task BelowZeroAsync(string kind, string code)
    {
        var target = await SeedUserAsync(coins: 100, xp: 100);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var delta in new[] { -101, -10_000 })
        {
            var problem = await AssertProblemAsync(await PostAsync(admin, target.Id, kind, delta), HttpStatusCode.Conflict);
            Assert.Equal(code, CodeOf(problem));
        }

        await AssertBalancesAsync(target, coins: 100, xp: 100); // không bị cắt về 0
        Assert.Equal(0, await CountActionsAsync(target));
    }

    [RequiresDatabaseFact]
    public async Task AdjustToExactlyZero_Succeeds()
    {
        var target = await SeedUserAsync(coins: 100, xp: 100);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var kind in Kinds)
        {
            Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, target.Id, kind, -100)).StatusCode);
        }

        await AssertBalancesAsync(target, coins: 0, xp: 0);
    }

    [RequiresDatabaseFact]
    public async Task Overflow_Returns409WithoutChange()
    {
        const int nearMax = int.MaxValue - 5_000;
        var target = await SeedUserAsync(coins: nearMax, xp: nearMax);
        try
        {
            var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

            foreach (var kind in Kinds)
            {
                foreach (var delta in new[] { 5_001, 10_000 })
                {
                    var problem = await AssertProblemAsync(await PostAsync(admin, target.Id, kind, delta), HttpStatusCode.Conflict);
                    Assert.True(CodeOf(problem) == "amount_overflow", $"{kind}, delta = {delta}: nhận {CodeOf(problem)}");
                }
            }

            await AssertBalancesAsync(target, nearMax, nearMax);
            Assert.Equal(0, await CountActionsAsync(target));

            foreach (var kind in Kinds)
            {
                Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, target.Id, kind, 5_000)).StatusCode); // vừa đúng int.MaxValue
            }

            await AssertBalancesAsync(target, int.MaxValue, int.MaxValue);
        }
        finally
        {
            // XP khổng lồ sẽ chiếm đầu bảng xếp hạng và làm hỏng XpLeaderboardTests (dùng chung DB tạm).
            await using var db = Fixture.CreateContext();
            await db.Users.Where(u => u.Id == target.Id).ExecuteDeleteAsync();
        }
    }

    // ---- Kết quả ----

    [RequiresDatabaseFact]
    public async Task Success_WritesOneLedgerRowLinkedToOneAction()
    {
        var target = await SeedUserAsync(coins: 100, xp: 150);
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var (coinRequest, xpRequest) = (Guid.NewGuid(), Guid.NewGuid());

        var coinResult = await ReadJsonAsync(await PostAsync(admin, target.Id, Coins, -40, requestId: coinRequest));
        var xpResult = await ReadJsonAsync(await PostAsync(admin, target.Id, Xp, 60, requestId: xpRequest));

        Assert.Equal(60, coinResult.GetProperty("coinBalance").GetInt32());
        Assert.Equal(210, xpResult.GetProperty("totalXp").GetInt32());
        Assert.Equal(2, xpResult.GetProperty("level").GetInt32()); // 200 XP là cấp 2

        await using var db = Fixture.CreateContext();
        var coinAction = await AssertActionAsync(db, coinRequest, AdminActionType.AdjustCoins, adminId, target.Id, -40);
        var xpAction = await AssertActionAsync(db, xpRequest, AdminActionType.AdjustXp, adminId, target.Id, 60);
        Assert.Equal(2, await CountActionsAsync(target));

        var coin = await db.CoinTransactions.AsNoTracking().SingleAsync(c => c.UserId == target.Id && c.Reason == CoinTransactionReason.AdminAdjustment);
        Assert.Equal((-40, (Guid?)coinAction.Id), (coin.Amount, coin.AdminActionId));
        var xp = await db.XpAdjustments.AsNoTracking().SingleAsync(x => x.UserId == target.Id);
        Assert.Equal((60, xpAction.Id), (xp.Delta, xp.AdminActionId));
        await AssertBalancesAsync(target, coins: 60, xp: 210);
    }

    [RequiresDatabaseFact]
    public async Task XpDecrease_LowersLevel_AndZeroXpLeavesLeaderboard()
    {
        var target = await SeedUserAsync(xp: 600); // đúng 600 XP là cấp 3
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        Assert.True(await IsOnLeaderboardAsync(target));

        var lowered = await ReadJsonAsync(await PostAsync(admin, target.Id, Xp, -1));
        Assert.Equal((599, 2), (lowered.GetProperty("totalXp").GetInt32(), lowered.GetProperty("level").GetInt32()));
        Assert.True(await IsOnLeaderboardAsync(target));

        var zero = await ReadJsonAsync(await PostAsync(admin, target.Id, Xp, -599));
        Assert.Equal((0, 1), (zero.GetProperty("totalXp").GetInt32(), zero.GetProperty("level").GetInt32()));
        Assert.False(await IsOnLeaderboardAsync(target));
        await AssertBalancesAsync(target, coins: 0, xp: 0);
    }

    // ---- Hỗ trợ ----

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client, Guid userId, string kind, int? delta, string? note = ValidNote, Guid? requestId = null) =>
        client.PostAsJsonAsync($"/api/admin/users/{userId}/{kind}", new { requestId = requestId ?? Guid.NewGuid(), delta, note });

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<AdminAction> AssertActionAsync(
        AppDbContext db, Guid requestId, AdminActionType type, Guid adminId, Guid targetId, int amount)
    {
        var action = await db.AdminActions.AsNoTracking().SingleAsync(a => a.RequestId == requestId);
        Assert.Equal((type, adminId, (Guid?)targetId, (int?)amount, ValidNote),
            (action.Action, action.AdminUserId, action.TargetUserId, action.Amount, action.Note));
        return action;
    }

    // Giới hạn lớn thay cho top 50: kết quả không phụ thuộc tài khoản XP cao còn sót lại từ test khác.
    private async Task<bool> IsOnLeaderboardAsync(User user)
    {
        await using var db = Fixture.CreateContext();
        var rows = await new UserRepository(db).GetTopByXpAsync(100_000, CancellationToken.None);
        return rows.Any(r => r.UserId == user.Id);
    }

    /// <summary>Kiểm số dư và cả hai bất biến (Xu và XP ba nguồn).</summary>
    private async Task AssertBalancesAsync(User user, int coins, int xp)
    {
        await using var db = Fixture.CreateContext();
        var current = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.Equal((coins, xp), (current.CoinBalance, current.TotalXp));
        await XpInvariant.AssertAsync(db, [user.Id]);
    }

    private async Task<int> CountActionsAsync(User target)
    {
        await using var db = Fixture.CreateContext();
        return await db.AdminActions.CountAsync(a => a.TargetUserId == target.Id);
    }

    private async Task<User> SeedUserAsync(int coins = 0, int xp = 0)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var user = new User
        {
            Id = id, Email = $"{id:N}@test.local", PasswordHash = "h", DisplayName = "Đích", CreatedAt = now,
            CoinBalance = coins, TotalXp = xp,
        };
        await using var db = Fixture.CreateContext();
        db.Users.Add(user);
        if (coins > 0)
        {
            db.CoinTransactions.Add(new CoinTransaction
            {
                Id = Guid.NewGuid(), UserId = id, Amount = coins, Reason = CoinTransactionReason.MatchReward, CreatedAt = now,
            });
        }

        if (xp > 0)
        {
            db.MatchRewards.Add(new MatchReward
            {
                Id = Guid.NewGuid(), UserId = id, RoomCode = "ABC123", RoomTopic = "Chủ đề", FinishedAt = now,
                Status = RewardStatus.Awarded, RewardRank = 1, Xp = xp,
            });
        }

        await db.SaveChangesAsync();
        return user;
    }
}
