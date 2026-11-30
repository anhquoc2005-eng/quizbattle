using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using QuizBattle.Application.Auth;

namespace QuizBattle.Api.Extensions;

public static class ClaimsPrincipalExtensions
{
    /// <summary>Đọc userId từ claim "sub" của JWT đã xác thực (xem TokenService).</summary>
    public static Guid GetUserId(this ClaimsPrincipal user)
    {
        var sub = user.Claims.First(c => c.Type == JwtRegisteredClaimNames.Sub).Value;
        return Guid.Parse(sub);
    }

    /// <summary>
    /// Đọc userId và phiên bản token. Thiếu claim phiên bản (token phát hành trước khi có tính năng khóa) là phiên bản 0:
    /// vẫn an toàn vì lần khóa đầu tiên đưa TokenVersion lên 1. Có claim nhưng sai dạng thì trả false.
    /// </summary>
    public static bool TryGetAccount(this ClaimsPrincipal user, out Guid userId, out int tokenVersion)
    {
        tokenVersion = 0;
        return Guid.TryParse(user.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out userId)
            && (user.FindFirst(ITokenService.VersionClaim) is not { } version
                || int.TryParse(version.Value, NumberStyles.None, CultureInfo.InvariantCulture, out tokenVersion));
    }
}
