using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using QuizBattle.Api.Extensions;
using QuizBattle.Application.Auth;

namespace QuizBattle.Tests.Api;

/// <summary>Chỉ nuốt lỗi hủy khi chính client đã hủy request, và khi đó phải từ chối. Mọi lỗi khác phải thoát ra.</summary>
public sealed class AccountAccessItemsTests
{
    [Fact]
    public async Task OnTokenValidated_ClientAborted_RejectsWithoutThrowing()
    {
        var context = CreateContext(new OperationCanceledException(), aborted: true);

        await AccountAccessItems.OnTokenValidatedAsync(context);

        Assert.NotNull(context.Result?.Failure);
        Assert.Equal(true, context.HttpContext.Items[AccountAccessItems.RejectedKey]);
        Assert.False(context.HttpContext.Items.ContainsKey(AccountAccessItems.RoleKey));
    }

    [Fact]
    public async Task OnTokenValidated_CanceledButClientStillConnected_Throws()
    {
        var context = CreateContext(new OperationCanceledException(), aborted: false);

        await Assert.ThrowsAsync<OperationCanceledException>(() => AccountAccessItems.OnTokenValidatedAsync(context));
    }

    [Fact]
    public async Task OnTokenValidated_DatabaseErrorWhileClientAborted_Throws()
    {
        var context = CreateContext(new InvalidOperationException("giả lập DB lỗi"), aborted: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => AccountAccessItems.OnTokenValidatedAsync(context));
    }

    private static TokenValidatedContext CreateContext(Exception failure, bool aborted)
    {
        var httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddSingleton<IAccountAccessService>(new ThrowingAccessService(failure))
                .BuildServiceProvider(),
            RequestAborted = new CancellationToken(canceled: aborted),
        };
        var scheme = new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, displayName: null, typeof(JwtBearerHandler));
        return new TokenValidatedContext(httpContext, scheme, new JwtBearerOptions())
        {
            Principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString())], "test")),
        };
    }

    private sealed class ThrowingAccessService(Exception failure) : IAccountAccessService
    {
        public Task<AccountAccess?> GetAccessAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken) =>
            Task.FromException<AccountAccess?>(failure);

        public Task EnsureActiveAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
