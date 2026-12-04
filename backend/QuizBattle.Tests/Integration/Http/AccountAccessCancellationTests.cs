using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using QuizBattle.Api.Middleware;
using QuizBattle.Application.Auth;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>
/// Client hủy request đúng lúc truy vấn kiểm tài khoản đang chạy (truy vấn Npgsql thật). Không được ghi log Error, nhưng các
/// lỗi khác vẫn phải ra 500 và vẫn được ghi log.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AccountAccessCancellationTests(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [RequiresDatabaseFact]
    public async Task ClientAbortsDuringAccessQuery_IsRejectedWithoutErrorLog()
    {
        using var logs = new LogRecorder();
        using var host = WithLogs(logs);
        var client = await CreateClientAsync(host);

        // Đối chứng: cùng host, không hủy thì thành công. Cũng xác nhận bộ ghi log bắt được lúc request kết thúc.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/ai-quota")).StatusCode);
        Assert.Contains("- 200 ", await logs.WaitForRequestFinishedAsync(Timeout));
        logs.Entries.Clear();

        await using var holder = new NpgsqlConnection(Fixture.ConnectionString);
        await holder.OpenAsync();
        await using var observer = new NpgsqlConnection(Fixture.ConnectionString);
        await observer.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var lockTable = new NpgsqlCommand("LOCK TABLE \"Users\" IN ACCESS EXCLUSIVE MODE", holder, transaction))
        {
            await lockTable.ExecuteNonQueryAsync(); // SELECT thường không chờ khóa dòng nên phải khóa cả bảng
        }

        using var abort = new CancellationTokenSource();
        var request = client.GetAsync("/api/ai-quota", abort.Token);
        await UserRowHolder.WaitUntilBlockedByAsync(observer, holder.ProcessID, 1, request);
        abort.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        // Vẫn giữ khóa bảng: request chỉ kết thúc được nhờ truy vấn đã bị hủy, không phải vì đọc xong.
        var finished = await logs.WaitForRequestFinishedAsync(Timeout);
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Error);
        Assert.Contains("- 401 ", finished);
    }

    [RequiresDatabaseFact]
    public async Task AccessCheckCanceledWhileClientConnected_Returns500AndLogsError()
    {
        using var logs = new LogRecorder();
        using var host = WithLogs(logs, services =>
        {
            services.RemoveAll<IAccountAccessService>();
            services.AddScoped<IAccountAccessService, CanceledAccessService>();
        });
        var client = await CreateClientAsync(host);

        await AssertProblemAsync(await client.GetAsync("/api/ai-quota"), HttpStatusCode.InternalServerError);

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error && e.Category == typeof(GlobalExceptionHandler).FullName);
    }

    private async Task<HttpClient> CreateClientAsync(WebApplicationFactory<Program> host)
    {
        var (_, original) = await Factory.CreateUserClientAsync(Fixture);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = original.DefaultRequestHeaders.Authorization;
        return client;
    }

    private WebApplicationFactory<Program> WithLogs(LogRecorder logs, Action<IServiceCollection>? configure = null) =>
        Factory.WithWebHostBuilder(builder => builder
            .ConfigureLogging(logging => logging
                .ClearProviders()
                .AddProvider(logs)
                .AddFilter<LogRecorder>(category: null, LogLevel.Information)) // đè mức Warning trong appsettings
            .ConfigureTestServices(services => configure?.Invoke(services)));

    /// <summary>Hủy do nguyên nhân khác, ví dụ một timeout bên trong: không liên quan tới client.</summary>
    private sealed class CanceledAccessService : IAccountAccessService
    {
        public Task<AccountAccess?> GetAccessAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken) =>
            throw new OperationCanceledException("giả lập timeout nội bộ");

        public Task EnsureActiveAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed record LogEntry(LogLevel Level, string Category, string Message);

    private sealed class LogRecorder : ILoggerProvider
    {
        private readonly BlockingCollection<string> _finished = [];

        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        /// <summary>Chờ host báo request đã kết thúc (kèm mã trạng thái); quá hạn thì lỗi chứ không treo.</summary>
        public Task<string> WaitForRequestFinishedAsync(TimeSpan timeout) => Task.Run(() =>
            _finished.TryTake(out var message, timeout) ? message : throw new TimeoutException("Request chưa kết thúc."));

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(LogRecorder owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var message = formatter(state, exception);
                owner.Entries.Enqueue(new LogEntry(logLevel, category, message));
                if (category == "Microsoft.AspNetCore.Hosting.Diagnostics" && message.StartsWith("Request finished", StringComparison.Ordinal))
                {
                    owner._finished.Add(message);
                }
            }
        }
    }
}
