using QuizBattle.Application.Common;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Application.Auth;

public sealed class AuthService(
    IUserRepository userRepository,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    TimeProvider timeProvider) : IAuthService
{
    // Dùng chung cho mọi lý do đăng nhập thất bại để không lộ email nào đã đăng ký (xem README, mục "Hạn chế đã biết").
    private const string LoginFailedMessage = "Email hoặc mật khẩu không đúng.";

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();

        if (await userRepository.FindByEmailAsync(email, cancellationToken) is not null)
        {
            throw new ConflictException("Email đã được sử dụng.");
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = request.DisplayName.Trim(),
            PasswordHash = passwordHasher.Hash(request.Password),
            CreatedAt = timeProvider.GetUtcNow(),
        };

        await userRepository.AddAsync(user, cancellationToken);

        return await BuildResponseAsync(user, cancellationToken);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await userRepository.FindByEmailAsync(email, cancellationToken);

        if (user is null || !passwordHasher.Verify(user.PasswordHash, request.Password))
        {
            throw new UnauthorizedException(LoginFailedMessage);
        }

        // Chỉ kiểm sau khi đúng mật khẩu: người không biết mật khẩu không dò được email nào đã đăng ký hay bị khóa.
        if (user.LockedAt is not null)
        {
            throw new ForbiddenException("Tài khoản đã bị khóa.", "ACCOUNT_LOCKED");
        }

        return await BuildResponseAsync(user, cancellationToken);
    }

    public async Task<UserDto> GetCurrentUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await userRepository.FindByIdAsync(userId, cancellationToken)
            ?? throw new UnauthorizedException("Người dùng không tồn tại.");

        return ToDto(user, user.Role);
    }

    private async Task<AuthResponse> BuildResponseAsync(User user, CancellationToken cancellationToken)
    {
        var token = tokenService.CreateToken(user);

        // Đọc lại role ngay trước khi trả về: user được đọc trước bước kiểm mật khẩu (chậm) nên role của nó có thể đã cũ.
        var access = await userRepository.GetAccessAsync(user.Id, cancellationToken)
            ?? throw new UnauthorizedException("Người dùng không tồn tại.");
        return new AuthResponse(token.Token, token.ExpiresAt, ToDto(user, access.Role));
    }

    private static UserDto ToDto(User user, UserRole role) => new(user.Id, user.Email, user.DisplayName, role.ToCode());
}
