using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using QuizBattle.Api.Middleware;
using QuizBattle.Application.AiQuota;
using QuizBattle.Application.Common;

namespace QuizBattle.Tests.Api;

public sealed class GlobalExceptionHandlerTests
{
    [Fact]
    public async Task GlobalExceptionHandler_UnauthorizedWithCode_WritesCodeExtension()
    {
        var (problem, status) = await HandleAsync(new UnauthorizedException("Phiên đăng nhập đã hết hạn.", "token_expired"));

        Assert.Equal(StatusCodes.Status401Unauthorized, status);
        Assert.Equal("token_expired", problem.Extensions["code"]);
    }

    [Fact]
    public async Task GlobalExceptionHandler_UnauthorizedWithoutCode_NoCodeExtension()
    {
        var (problem, status) = await HandleAsync(new UnauthorizedException("Sai email hoặc mật khẩu."));

        Assert.Equal(StatusCodes.Status401Unauthorized, status);
        Assert.False(problem.Extensions.ContainsKey("code"));
    }

    [Fact]
    public async Task GlobalExceptionHandler_Forbidden_Returns403WithCode()
    {
        var (problem, status) = await HandleAsync(new ForbiddenException("Tài khoản đã bị khóa.", "ACCOUNT_LOCKED"));

        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Equal("Tài khoản đã bị khóa.", problem.Title);
        Assert.Equal("ACCOUNT_LOCKED", problem.Extensions["code"]);
    }

    [Fact]
    public async Task GlobalExceptionHandler_SessionReplaced_Returns401WithCode()
    {
        var (problem, status) = await HandleAsync(new SessionReplacedException("Bạn đã vào phòng từ thiết bị khác."));

        Assert.Equal(StatusCodes.Status401Unauthorized, status);
        Assert.Equal("session_replaced", problem.Extensions["code"]);
    }

    [Fact]
    public async Task GlobalExceptionHandler_ConflictWithCode_WritesCodeExtension()
    {
        var (problem, status) = await HandleAsync(new ConflictException("Bạn đã sở hữu món này.", "already_owned"));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.Equal("already_owned", problem.Extensions["code"]);
    }

    [Fact]
    public async Task GlobalExceptionHandler_ConflictWithoutCode_NoCodeExtension()
    {
        var (problem, status) = await HandleAsync(new ConflictException("Email đã được sử dụng."));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.False(problem.Extensions.ContainsKey("code"));
    }

    [Fact]
    public async Task GlobalExceptionHandler_NotFoundWithCode_WritesCodeExtension()
    {
        var (problem, status) = await HandleAsync(new NotFoundException("Không tìm thấy món đồ.", "item_not_found"));

        Assert.Equal(StatusCodes.Status404NotFound, status);
        Assert.Equal("item_not_found", problem.Extensions["code"]);
    }

    [Fact]
    public async Task GlobalExceptionHandler_NotFoundWithoutCode_NoCodeExtension()
    {
        var (problem, _) = await HandleAsync(new NotFoundException("Không tìm thấy phòng."));

        Assert.False(problem.Extensions.ContainsKey("code"));
    }

    [Fact]
    public async Task GlobalExceptionHandler_ValidationWithCode_WritesCodeAndErrors()
    {
        var (problem, status) = await HandleAsync(new RequestValidationException("hair", "Kiểu tóc không có.", "unknown_variant"));

        Assert.Equal(StatusCodes.Status400BadRequest, status);
        Assert.Equal("unknown_variant", problem.Extensions["code"]);
        var errors = Assert.IsType<Dictionary<string, string[]>>(problem.Extensions["errors"]);
        Assert.Equal(["Kiểu tóc không có."], errors["hair"]);
    }

    [Fact]
    public async Task GlobalExceptionHandler_ValidationWithoutCode_NoCodeExtension()
    {
        var (problem, _) = await HandleAsync(new RequestValidationException("limit", "limit phải từ 1 đến 50."));

        Assert.False(problem.Extensions.ContainsKey("code"));
    }

    [Fact]
    public async Task GlobalExceptionHandler_ConflictWithField_WritesCodeAndErrors()
    {
        var (problem, status) = await HandleAsync(new ConflictException("Bạn chưa sở hữu món này.", "item_not_owned", "hair"));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.Equal("item_not_owned", problem.Extensions["code"]);
        var errors = Assert.IsType<Dictionary<string, string[]>>(problem.Extensions["errors"]);
        Assert.Equal(["Bạn chưa sở hữu món này."], errors["hair"]);
    }

    [Fact]
    public async Task GlobalExceptionHandler_ConflictWithoutField_NoErrorsExtension()
    {
        var (problem, _) = await HandleAsync(new ConflictException("Bạn đã sở hữu món này.", "already_owned"));

        Assert.False(problem.Extensions.ContainsKey("errors"));
    }

    [Theory]
    [InlineData(AiLimitKind.User, "AI_DAILY_LIMIT_USER")]
    [InlineData(AiLimitKind.Global, "AI_DAILY_LIMIT_GLOBAL")]
    public async Task GlobalExceptionHandler_AiDailyLimit_Returns429WithCodeAndResetAt(AiLimitKind kind, string expectedCode)
    {
        var resetAt = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.FromHours(7));

        var (problem, status) = await HandleAsync(new AiDailyLimitException(kind, resetAt));

        Assert.Equal(StatusCodes.Status429TooManyRequests, status);
        Assert.Equal(expectedCode, problem.Extensions["code"]);
        Assert.Equal("2026-11-20T00:00:00+07:00", problem.Extensions["resetAt"]);
        Assert.Null(problem.Detail); // không lộ stack trace
    }

    private static async Task<(ProblemDetails Problem, int Status)> HandleAsync(Exception exception)
    {
        var problemDetails = new CapturingProblemDetailsService();
        var handler = new GlobalExceptionHandler(problemDetails, NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        return (problemDetails.Captured!, context.Response.StatusCode);
    }

    private sealed class CapturingProblemDetailsService : IProblemDetailsService
    {
        public ProblemDetails? Captured { get; private set; }

        public ValueTask WriteAsync(ProblemDetailsContext context)
        {
            Captured = context.ProblemDetails;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context)
        {
            Captured = context.ProblemDetails;
            return ValueTask.FromResult(true);
        }
    }
}
