using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Danh sách tài khoản của admin. DB tạm dùng chung nên mỗi test tìm theo một chuỗi đánh dấu riêng.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminUsersHttpTests(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    private const string UsersUrl = "/api/admin/users";

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [RequiresDatabaseFact]
    public async Task Users_Anonymous401_User403_Admin200()
    {
        var (_, user) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        await AssertProblemAsync(await Factory.CreateClient().GetAsync(UsersUrl), HttpStatusCode.Unauthorized);
        await AssertProblemAsync(await user.GetAsync(UsersUrl), HttpStatusCode.Forbidden);
        var page = await GetUsersAsync(admin, "");
        Assert.NotEmpty(page.GetProperty("items").EnumerateArray()); // không có search thì lấy tất cả
        Assert.Equal(20, page.GetProperty("pageSize").GetInt32());
    }

    [RequiresDatabaseFact]
    public async Task Users_SearchEmailOrName_IsCaseInsensitive()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var mark = NewMark();
        var byEmail = await SeedUserAsync(email: $"mail-{mark}@test.local", displayName: "Người khác");
        var byName = await SeedUserAsync(displayName: $"Đặng {mark}");

        Assert.Equal(new[] { byEmail.Id, byName.Id }.Order(), (await SearchIdsAsync(admin, mark.ToUpperInvariant())).Order());
        Assert.Equal([byEmail.Id], await SearchIdsAsync(admin, $"MAIL-{mark}@TEST"));
        Assert.Equal([byName.Id], await SearchIdsAsync(admin, $"ĐẶNG {mark}")); // chữ có dấu cũng không phân biệt hoa thường
        Assert.Equal([byName.Id], await SearchIdsAsync(admin, $"  đặng {mark}  ")); // bỏ khoảng trắng hai đầu
        Assert.Empty(await SearchIdsAsync(admin, $"{mark}-không-có"));
    }

    [RequiresDatabaseFact]
    public async Task Users_SearchWildcards_AreLiteral()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var mark = NewMark();

        // "axb" và "axxb" là mồi: nếu % hoặc _ còn là ký tự đại diện thì các từ khóa dưới đây sẽ khớp cả chúng.
        var users = new Dictionary<string, Guid>();
        foreach (var name in new[] { "a%b", "a_b", @"a\b", @"a\%b", "axb", "axxb" })
        {
            users[name] = (await SeedUserAsync(displayName: $"{mark}{name}")).Id;
        }

        foreach (var (name, id) in users)
        {
            Assert.Equal([id], await SearchIdsAsync(admin, $"{mark}{name}"));
        }

        Assert.Empty(await SearchIdsAsync(admin, $"{mark}%"));
    }

    [RequiresDatabaseFact]
    public async Task Users_Pagination_IsStable()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var mark = NewMark();

        // Ba người ở giữa trùng CreatedAt và nằm ở hai trang khác nhau.
        var users = new List<User>();
        foreach (var minute in new[] { 0, 1, 1, 1, 2 })
        {
            users.Add(await SeedUserAsync(displayName: mark, createdAt: Start.AddMinutes(minute)));
        }

        var ids = new List<Guid>();
        for (var page = 1; page <= 4; page++)
        {
            var result = await GetUsersAsync(admin, $"?search={mark}&page={page}&pageSize=2");
            Assert.Equal(5, result.GetProperty("totalCount").GetInt32()); // tổng theo bộ lọc, không phải cả bảng
            Assert.Equal(page, result.GetProperty("page").GetInt32());
            ids.AddRange(IdsOf(result));
        }

        // Trang 4 rỗng. Postgres so uuid theo byte, bằng thứ tự chuỗi hex.
        Assert.Equal(
            users.OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Id.ToString("N"), StringComparer.Ordinal).Select(u => u.Id),
            ids);
    }

    [RequiresDatabaseFact]
    public async Task Users_InvalidSearchOrPage_Returns400WithCode()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var (query, code) in new[]
        {
            ($"search={new string('a', 101)}", "invalid_search"),
            ("search=a%00b", "invalid_search"), // ký tự NUL: Postgres không nhận
            ("page=0", "invalid_page"),
            ("pageSize=0", "invalid_page"),
            ("pageSize=51", "invalid_page"),
            ($"page={int.MaxValue}&pageSize=50", "invalid_page"),
        })
        {
            var problem = await AssertProblemAsync(await admin.GetAsync($"{UsersUrl}?{query}"), HttpStatusCode.BadRequest);
            Assert.Equal(code, CodeOf(problem));
        }

        // Giá trị biên còn hợp lệ.
        await GetUsersAsync(admin, $"?search={new string('a', 100)}&pageSize=50");
    }

    [RequiresDatabaseFact]
    public async Task Users_Response_HasExpectedFieldsAndNoSecrets()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var mark = NewMark();
        var lockedAt = Start.AddDays(1);
        var user = await SeedUserAsync(
            displayName: mark, createdAt: Start, configure: u =>
            {
                u.PasswordHash = "SECRET-HASH";
                u.Role = UserRole.Admin;
                u.LockedAt = lockedAt;
                u.TokenVersion = 987654;
                u.TotalXp = 200;
                u.CoinBalance = 35;
            });

        var result = await GetUsersAsync(admin, $"?search={mark}");
        var item = Assert.Single(result.GetProperty("items").EnumerateArray());

        // Đúng bộ trường này, không hơn: thêm cột nhạy cảm vào DTO dưới bất kỳ tên nào cũng làm test đỏ.
        Assert.Equal(
            ["coinBalance", "createdAt", "displayName", "email", "id", "isLocked", "level", "lockedAt", "role", "totalXp"],
            item.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("SECRET-HASH", result.ToString());
        Assert.DoesNotContain("987654", result.ToString());

        Assert.Equal(user.Email, item.GetProperty("email").GetString());
        Assert.Equal("admin", item.GetProperty("role").GetString());
        Assert.True(item.GetProperty("isLocked").GetBoolean());
        Assert.Equal(lockedAt, item.GetProperty("lockedAt").GetDateTimeOffset());
        Assert.Equal(2, item.GetProperty("level").GetInt32()); // đúng 200 XP là cấp 2
        Assert.Equal(200, item.GetProperty("totalXp").GetInt32());
        Assert.Equal(35, item.GetProperty("coinBalance").GetInt32());
        Assert.Equal(Start, item.GetProperty("createdAt").GetDateTimeOffset());
    }

    // ---- Hỗ trợ ----

    private static string NewMark() => Guid.NewGuid().ToString("N")[..16];

    private static async Task<JsonElement> GetUsersAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync(UsersUrl + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<Guid> IdsOf(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    private static async Task<List<Guid>> SearchIdsAsync(HttpClient client, string search) =>
        IdsOf(await GetUsersAsync(client, $"?search={Uri.EscapeDataString(search)}"));

    private async Task<User> SeedUserAsync(
        string displayName, string? email = null, DateTimeOffset? createdAt = null, Action<User>? configure = null)
    {
        var id = Guid.NewGuid();
        var user = new User
        {
            Id = id, Email = email ?? $"{id:N}@test.local", PasswordHash = "h", DisplayName = displayName,
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
        };
        configure?.Invoke(user);
        await using var db = Fixture.CreateContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }
}
