using QuizBattle.Application.Auth;
using QuizBattle.Application.Common;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Tests.TestHelpers;

namespace QuizBattle.Tests.Auth;

public sealed class AccountAccessServiceTests
{
    [Fact]
    public async Task GetAccess_ActiveAndSameVersion_ReturnsRoleFromRepository()
    {
        var (service, user) = Create(lockedAt: null, version: 2, UserRole.Admin);

        var access = await service.GetAccessAsync(user.Id, 2, CancellationToken.None);

        Assert.Equal(UserRole.Admin, access?.Role);
        await service.EnsureActiveAsync(user.Id, 2, CancellationToken.None); // không ném
    }

    [Theory]
    [InlineData(true, 2)] // bị khóa dù đúng phiên bản
    [InlineData(false, 1)] // token cũ
    [InlineData(false, 3)] // token "mới hơn" DB cũng không hợp lệ
    public async Task GetAccess_LockedOrDifferentVersion_IsRejected(bool locked, int tokenVersion)
    {
        var (service, user) = Create(locked ? DateTimeOffset.UtcNow : null, version: 2);

        Assert.Null(await service.GetAccessAsync(user.Id, tokenVersion, CancellationToken.None));
        await Assert.ThrowsAsync<AccountRejectedException>(() => service.EnsureActiveAsync(user.Id, tokenVersion, CancellationToken.None));
    }

    [Fact]
    public async Task GetAccess_UnknownUser_IsRejected()
    {
        var (service, _) = Create(lockedAt: null, version: 0);

        Assert.Null(await service.GetAccessAsync(Guid.NewGuid(), 0, CancellationToken.None));
        await Assert.ThrowsAsync<AccountRejectedException>(() => service.EnsureActiveAsync(Guid.NewGuid(), 0, CancellationToken.None));
    }

    private static (AccountAccessService Service, User User) Create(DateTimeOffset? lockedAt, int version, UserRole role = UserRole.User)
    {
        var user = new User
        {
            Id = Guid.NewGuid(), Email = "user@example.com", PasswordHash = "x", DisplayName = "Alice",
            CreatedAt = DateTimeOffset.UtcNow, LockedAt = lockedAt, TokenVersion = version, Role = role,
        };
        var repository = new FakeUserRepository();
        repository.Users.Add(user);
        return (new AccountAccessService(repository), user);
    }
}
