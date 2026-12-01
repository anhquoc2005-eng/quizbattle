using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using QuizBattle.Api.Extensions;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Thống kê qua HTTP, và rà soát toàn bộ endpoint /api/admin (T051).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminStatsHttpTests(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    private static readonly string[] ExpectedEndpoints =
    [
        "DELETE api/admin/rooms/{code}",
        "GET api/admin/actions",
        "GET api/admin/rooms/{code}",
        "GET api/admin/stats",
        "GET api/admin/users",
        "POST api/admin/users/{id:guid}/coin-adjustments",
        "POST api/admin/users/{id:guid}/lock",
        "POST api/admin/users/{id:guid}/unlock",
        "POST api/admin/users/{id:guid}/xp-adjustments",
    ];

    [RequiresDatabaseFact]
    public async Task Stats_Anonymous401_User403_Admin200()
    {
        var (_, user) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        await AssertProblemAsync(await Factory.CreateClient().GetAsync("/api/admin/stats"), HttpStatusCode.Unauthorized);
        Assert.Null(CodeOf(await AssertProblemAsync(await user.GetAsync("/api/admin/stats"), HttpStatusCode.Forbidden)));

        var response = await admin.GetAsync("/api/admin/stats");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stats = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            ["aiCallsToday", "finishedMatchesLast7Days", "finishedMatchesToday", "practiceXpToday", "roomsByStatus", "totalUsers"],
            NamesOf(stats));
        Assert.Equal(["draft", "finished", "inProgress", "lobby"], NamesOf(stats.GetProperty("roomsByStatus")));
        Assert.True(stats.GetProperty("totalUsers").GetInt32() >= 2);
    }

    /// <summary>Chốt hành vi: giá trị không đổi được sang int là lỗi 400 mặc định của ASP.NET, không có code.</summary>
    [RequiresDatabaseFact]
    public async Task Paging_NonNumericOrBeyondInt_Returns400WithoutCode()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var path in new[] { "users", "actions" })
        {
            foreach (var query in new[] { "page=abc", $"page={int.MaxValue + 1L}", "pageSize=abc", $"pageSize={int.MaxValue + 1L}" })
            {
                var response = await admin.GetAsync($"/api/admin/{path}?{query}");
                Assert.Null(CodeOf(await AssertProblemAsync(response, HttpStatusCode.BadRequest)));
            }
        }
    }

    /// <summary>Đọc endpoint thật đã đăng ký, không chỉ AdminController: endpoint mới ở controller khác cũng không lọt.</summary>
    [RequiresDatabaseFact]
    public void AdminEndpoints_AllRequireAdminPolicyAndRateLimit()
    {
        _ = Factory.CreateClient(); // khởi động host để endpoint được đăng ký
        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/admin", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(ExpectedEndpoints, endpoints.SelectMany(NamesOf).Order(StringComparer.Ordinal));
        Assert.All(endpoints, endpoint =>
        {
            var name = string.Join(", ", NamesOf(endpoint));
            Assert.True(
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == AccountAccessItems.AdminPolicy),
                $"{name}: thiếu policy {AccountAccessItems.AdminPolicy}");
            Assert.True(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null, $"{name}: có AllowAnonymous");
            Assert.True(
                endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == RateLimitRejection.AdminPolicy,
                $"{name}: sai hoặc thiếu rate limit {RateLimitRejection.AdminPolicy}");
            Assert.True(endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>() is null, $"{name}: có DisableRateLimiting");
        });
    }

    private static IEnumerable<string> NamesOf(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods
            .Select(method => $"{method} {endpoint.RoutePattern.RawText!.TrimStart('/')}");

    private static IEnumerable<string> NamesOf(JsonElement json) =>
        json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);
}
