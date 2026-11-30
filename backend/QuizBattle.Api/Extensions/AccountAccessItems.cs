using Microsoft.AspNetCore.Authentication.JwtBearer;
using QuizBattle.Application.Auth;

namespace QuizBattle.Api.Extensions;

/// <summary>
/// Kết quả kiểm tài khoản của request hiện tại, ghi vào HttpContext.Items ở OnTokenValidated để authorization policy đọc.
/// Không đưa role vào claim: claim đi theo token, còn quyền phải lấy từ DB ở mỗi request.
/// </summary>
public static class AccountAccessItems
{
    /// <summary>Có giá trị true khi chữ ký và hạn của JWT hợp lệ nhưng tài khoản bị khóa, lệch phiên bản hoặc không tồn tại.</summary>
    public const string RejectedKey = "account.rejected";

    /// <summary>UserRole đọc từ DB; chỉ có khi token được chấp nhận.</summary>
    public const string RoleKey = "account.role";

    public static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var httpContext = context.HttpContext;

        // Không try/catch: DB lỗi phải ra 500. Nếu trả 401, frontend sẽ xóa phiên đăng nhập của người dùng.
        var access = context.Principal is { } principal && principal.TryGetAccount(out var userId, out var tokenVersion)
            ? await httpContext.RequestServices.GetRequiredService<IAccountAccessService>()
                .GetAccessAsync(userId, tokenVersion, httpContext.RequestAborted)
            : null;

        if (access is null)
        {
            httpContext.Items[RejectedKey] = true;
            context.Fail("Tài khoản bị khóa, không tồn tại hoặc token thuộc phiên bản cũ.");
            return;
        }

        httpContext.Items[RoleKey] = access.Role;
    }
}
