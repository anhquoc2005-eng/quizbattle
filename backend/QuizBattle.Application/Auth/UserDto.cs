namespace QuizBattle.Application.Auth;

/// <summary>Role ("user"/"admin") đọc từ DB, chỉ để client ẩn/hiện giao diện; quyền thật do policy ở server quyết định.</summary>
public sealed record UserDto(Guid Id, string Email, string DisplayName, string Role);
