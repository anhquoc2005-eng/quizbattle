using QuizBattle.Application.Common;

namespace QuizBattle.Application.Auth;

public sealed class AccountAccessService(IUserRepository userRepository) : IAccountAccessService
{
    public async Task<AccountAccess?> GetAccessAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken)
    {
        var access = await userRepository.GetAccessAsync(userId, cancellationToken);
        return access is not null && access.Accepts(tokenVersion) ? access : null;
    }

    public async Task EnsureActiveAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken)
    {
        if (await GetAccessAsync(userId, tokenVersion, cancellationToken) is null)
        {
            throw new AccountRejectedException("Tài khoản đã bị khóa hoặc phiên đăng nhập không còn hiệu lực.");
        }
    }
}
