using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Endpoint đo tạm /api/auth/probe: trơ khi chưa bật cờ, không lộ bí mật, cookie đúng thuộc tính.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuthProbeHttpTests(DatabaseFixture fixture)
{
    private const string Url = "/api/auth/probe";
    private const string Secret = "probe-secret-7f3a9c2e-do-not-leak";
    private const string SecretHeader = "x-origin-secret";

    private ApiFactory CreateFactory(string enabled) => new(fixture, extraSettings: new Dictionary<string, string>
    {
        ["Diagnostics__AuthProbeEnabled"] = enabled,
        ["Proxy__OriginSecret"] = Secret,
    });

    // "" và "false" đều phải tắt: không dựa vào việc biến vắng mặt (máy dev/test trước có thể để lại biến).
    [RequiresDatabaseFact]
    public Task Probe_FlagEmpty_Returns404WithoutSetCookie() => AssertDisabledAsync("");

    [RequiresDatabaseFact]
    public Task Probe_FlagFalse_Returns404WithoutSetCookie() => AssertDisabledAsync("false");

    private async Task AssertDisabledAsync(string enabled)
    {
        using var factory = CreateFactory(enabled);

        var response = await factory.CreateClient().GetAsync(Url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [RequiresDatabaseFact]
    public async Task Probe_CorrectSecret_MatchesTrue_AndSecretNotInBody()
    {
        using var factory = CreateFactory("true");

        var (secret, raw) = await GetOriginSecretAsync(factory, Secret);

        Assert.True(secret.GetProperty("configured").GetBoolean());
        Assert.True(secret.GetProperty("present").GetBoolean());
        Assert.True(secret.GetProperty("matches").GetBoolean());
        Assert.DoesNotContain(Secret, raw);
    }

    [RequiresDatabaseFact]
    public async Task Probe_WrongOrMissingSecret_MatchesFalse_AndSecretNotInBody()
    {
        using var factory = CreateFactory("true");

        foreach (var sent in new[] { "wrong-secret", Secret + "x", null })
        {
            var (secret, raw) = await GetOriginSecretAsync(factory, sent);

            Assert.True(secret.GetProperty("configured").GetBoolean());
            Assert.Equal(sent is not null, secret.GetProperty("present").GetBoolean());
            Assert.False(secret.GetProperty("matches").GetBoolean());
            Assert.DoesNotContain(Secret, raw);
        }
    }

    [RequiresDatabaseFact]
    public async Task Probe_Enabled_SetsHttpOnlySecureLaxCookieOnAuthPath_NoDomain()
    {
        using var factory = CreateFactory("true");

        var response = await factory.CreateClient().GetAsync(Url);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        var setCookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        var issued = body.GetProperty("cookie").GetProperty("issued").GetString();
        Assert.Matches("^[0-9A-F]{32}$", issued);
        Assert.StartsWith($"qb_probe={issued};", setCookie);
        var attributes = setCookie.Split(';').Skip(1).Select(a => a.Trim().ToLowerInvariant()).ToList();
        Assert.Contains("httponly", attributes);
        Assert.Contains("secure", attributes);
        Assert.Contains("samesite=lax", attributes);
        Assert.Contains("path=/api/auth", attributes);
        Assert.Contains("max-age=300", attributes);
        Assert.DoesNotContain(attributes, a => a.StartsWith("domain"));
    }

    [RequiresDatabaseFact]
    public async Task Probe_CookieSentBack_ReceivedEqualsIssued()
    {
        using var factory = CreateFactory("true");
        var client = factory.CreateClient();
        var first = await (await client.GetAsync(Url)).Content.ReadFromJsonAsync<JsonElement>();
        var issued = first.GetProperty("cookie").GetProperty("issued").GetString();
        Assert.Equal(JsonValueKind.Null, first.GetProperty("cookie").GetProperty("received").ValueKind);

        // TestServer chạy http nên CookieContainer không gửi lại cookie Secure: tự gắn header Cookie như trình duyệt (https).
        var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Headers.Add("Cookie", $"qb_probe={issued}");
        var second = await (await client.SendAsync(request)).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(issued, second.GetProperty("cookie").GetProperty("received").GetString());
    }

    [RequiresDatabaseFact]
    public async Task Probe_Enabled_CacheControlNoStore()
    {
        using var factory = CreateFactory("true");

        var response = await factory.CreateClient().GetAsync(Url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    private static async Task<(JsonElement Secret, string Raw)> GetOriginSecretAsync(ApiFactory factory, string? sent)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Url);
        if (sent is not null)
        {
            request.Headers.Add(SecretHeader, sent);
        }

        var response = await factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        return (JsonDocument.Parse(raw).RootElement.GetProperty("originSecret").Clone(), raw);
    }
}
