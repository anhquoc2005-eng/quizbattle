using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using QuizBattle.Application.Auth;
using QuizBattle.Domain.Enums;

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

    /// <summary>Tên authorization policy của /api/admin.</summary>
    public const string AdminPolicy = "Admin";

    /// <summary>Đã đăng nhập (không thì 401) và role trong DB là admin (không thì 403). Không đọc claim nào.</summary>
    public static void ConfigureAdminPolicy(AuthorizationPolicyBuilder policy) => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context => context.Resource is HttpContext httpContext && httpContext.Items[RoleKey] is UserRole.Admin);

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
