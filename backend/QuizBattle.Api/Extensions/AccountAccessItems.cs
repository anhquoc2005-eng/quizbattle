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

    /// <summary>Tên authorization policy của endpoint SignalR.</summary>
    public const string HubPolicy = "HubAccess";

    /// <summary>
    /// Từ chối kết nối (401) khi OnTokenValidated đã đánh dấu tài khoản không hợp lệ. Không yêu cầu đăng nhập: khách và JWT
    /// hết hạn không có cờ này nên vẫn kết nối như trước. Chỉ gọi context.Fail() là chưa đủ vì hub cho phép kết nối ẩn danh.
    /// </summary>
    public static void ConfigureHubPolicy(AuthorizationPolicyBuilder policy) => policy
        .RequireAssertion(context => context.Resource is HttpContext httpContext && !httpContext.Items.ContainsKey(RejectedKey));

    /// <summary>Đã đăng nhập (không thì 401) và role trong DB là admin (không thì 403). Không đọc claim nào.</summary>
    public static void ConfigureAdminPolicy(AuthorizationPolicyBuilder policy) => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context => context.Resource is HttpContext httpContext && httpContext.Items[RoleKey] is UserRole.Admin);

    public static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var httpContext = context.HttpContext;

        AccountAccess? access;
        try
        {
            access = context.Principal is { } principal && principal.TryGetAccount(out var userId, out var tokenVersion)
                ? await httpContext.RequestServices.GetRequiredService<IAccountAccessService>()
                    .GetAccessAsync(userId, tokenVersion, httpContext.RequestAborted)
                : null;
        }
        catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
        {
            // Client đã hủy request: để lỗi thoát ra thì JwtBearerHandler ghi một dòng Error vô nghĩa. Chưa kiểm được tài khoản
            // nên vẫn phải từ chối. CHỈ bắt đúng trường hợp này: DB lỗi phải ra 500, vì nếu trả 401 thì frontend sẽ xóa phiên
            // đăng nhập của người dùng.
            access = null;
        }

        if (access is null)
        {
            httpContext.Items[RejectedKey] = true;
            context.Fail("Tài khoản bị khóa, không tồn tại hoặc token thuộc phiên bản cũ.");
            return;
        }

        httpContext.Items[RoleKey] = access.Role;
    }
}
