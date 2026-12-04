using QuizBattle.Domain.Entities;

namespace QuizBattle.Application.Auth;

public interface ITokenService
{
    /// <summary>Tên claim chứa User.TokenVersion lúc phát hành. Token thiếu claim này được coi là phiên bản 0.</summary>
    public const string VersionClaim = "tv";

    AuthToken CreateToken(User user);
}
