using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace QuizBattle.Api.Controllers;

/// <summary>
/// Công cụ đo TẠM cho Tính năng 7 (refresh token): xem IP khách, header bí mật và cookie đi qua rewrite của Vercel ra sao.
/// Tắt mặc định (Diagnostics:AuthProbeEnabled), khi tắt trả 404 như không tồn tại. Xóa cả file sau khi đo xong.
/// Không có nghiệp vụ hay DB nên không tách Service. Không log, không trả giá trị bí mật.
/// </summary>
[ApiController]
[Route("api/auth/probe")]
public sealed class AuthProbeController(IConfiguration configuration) : ControllerBase
{
    private const string ProbeCookie = "qb_probe";
    private const string OriginSecretHeader = "x-origin-secret";

    private static readonly string[] ReportedHeaders =
    [
        "CF-Connecting-IP", "X-Forwarded-For", "X-Real-IP", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Original-For", "X-Original-Proto",
    ];

    [HttpGet]
    public IActionResult Get()
    {
        // Đọc mỗi lần gọi; TryParse để "" hay giá trị lạ đều coi là tắt thay vì ném lỗi.
        if (!bool.TryParse(configuration["Diagnostics:AuthProbeEnabled"], out var enabled) || !enabled)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";

        var issued = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        Response.Cookies.Append(ProbeCookie, issued, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/api/auth",
            MaxAge = TimeSpan.FromMinutes(5),
        });

        var headers = ReportedHeaders.ToDictionary(name => name, name => Request.Headers.TryGetValue(name, out var v) ? v.ToString() : null);
        var vercelHeaderNames = Request.Headers.Keys
            .Where(name => name.StartsWith("x-vercel-", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(new AuthProbeResponse(
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            headers,
            vercelHeaderNames,
            CheckOriginSecret(),
            new ProbeCookieInfo(Request.Cookies[ProbeCookie], issued)));
    }

    private OriginSecretInfo CheckOriginSecret()
    {
        var expected = configuration["Proxy:OriginSecret"];
        var configured = !string.IsNullOrEmpty(expected);
        var present = Request.Headers.TryGetValue(OriginSecretHeader, out var actual) && !string.IsNullOrEmpty(actual.ToString());
        var matches = configured && present
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected!), Encoding.UTF8.GetBytes(actual.ToString()));
        return new OriginSecretInfo(configured, present, matches);
    }

    private sealed record AuthProbeResponse(
        string? RemoteIp,
        Dictionary<string, string?> Headers,
        List<string> VercelHeaderNames,
        OriginSecretInfo OriginSecret,
        ProbeCookieInfo Cookie);

    private sealed record OriginSecretInfo(bool Configured, bool Present, bool Matches);

    private sealed record ProbeCookieInfo(string? Received, string Issued);
}
