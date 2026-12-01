using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Npgsql;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Đếm lỗi deadlock (40P01) ngay khi Npgsql ném ra trong tiến trình test, kể cả lỗi bị EF bọc lại, bị bắt hay bị API (chạy
/// cùng tiến trình) đổi thành 500. Không dùng DbCommandInterceptor.CommandFailed: SELECT ... FOR UPDATE nhiều dòng khóa dần
/// từng dòng nên lỗi nổ khi ĐỌC dòng kế tiếp, lúc đó interceptor không được gọi. Các test *_Deadlocks chứng minh bộ đếm bắt
/// được cả hai kiểu. Mọi test dùng DB nằm chung một collection (chạy lần lượt) nên không đếm nhầm của test khác.
/// </summary>
public sealed class DeadlockCounter : IDisposable
{
    // Một lỗi có thể được ném lại nhiều lần khi đi qua các hàm async: chỉ đếm một lần cho mỗi đối tượng.
    private readonly ConcurrentDictionary<PostgresException, byte> _seen = new(ReferenceEqualityComparer.Instance);

    public DeadlockCounter() => AppDomain.CurrentDomain.FirstChanceException += Record;

    public int Count => _seen.Count;

    public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= Record;

    /// <summary>Gọi TRƯỚC khi kiểm kết quả của vòng, để deadlock báo ra đúng là deadlock chứ không phải "sai mã lỗi".</summary>
    public void AssertNone(int round) =>
        Assert.True(Count == 0, $"Vòng {round + 1}: có {Count} lỗi deadlock 40P01");

    private void Record(object? sender, FirstChanceExceptionEventArgs args)
    {
        if (args.Exception is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected } deadlock)
        {
            _seen.TryAdd(deadlock, 0);
        }
    }
}

public static class ConcurrencyTestSupport
{
    /// <summary>Số vòng tối thiểu của mỗi test đồng thời ở bản không mutation.</summary>
    public const int Rounds = 20;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>Hook chờ đủ các bên cùng tới điểm hẹn; quá hạn thì ném lỗi chứ không treo test.</summary>
    public static Func<Task> MeetAt(Barrier barrier) => () =>
        barrier.SignalAndWait(Timeout) ? Task.CompletedTask : throw new TimeoutException("Các giao dịch không gặp nhau ở barrier.");
}

/// <summary>
/// Một transaction của test giữ khóa các dòng Users (hoặc dòng của bảng khác), để các thao tác cần thử chắc chắn đã chạy tới câu khóa rồi mới được
/// đi tiếp. Nhờ đó thứ tự xảy ra do test quyết định, không phụ thuộc may rủi về thời gian.
/// </summary>
public sealed class UserRowHolder : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlConnection _observer;
    private readonly NpgsqlTransaction _transaction;

    private UserRowHolder(NpgsqlConnection connection, NpgsqlConnection observer, NpgsqlTransaction transaction) =>
        (_connection, _observer, _transaction) = (connection, observer, transaction);

    public static Task<UserRowHolder> LockAsync(DatabaseFixture fixture, params Guid[] userIds) =>
        LockRowsAsync(fixture, "Users", "FOR UPDATE", userIds);

    /// <summary>
    /// Giữ dòng của bảng bất kỳ. lockMode "FOR SHARE" chặn bên sửa/xóa dòng nhưng vẫn cho FOR SHARE và KEY SHARE (của FK) đi qua.
    /// table và lockMode được ghép thẳng vào SQL nên chỉ truyền hằng số.
    /// </summary>
    public static async Task<UserRowHolder> LockRowsAsync(DatabaseFixture fixture, string table, string lockMode, params Guid[] ids)
    {
        var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var observer = new NpgsqlConnection(fixture.ConnectionString);
        await observer.OpenAsync();
        var holder = new UserRowHolder(connection, observer, await connection.BeginTransactionAsync());

        await using var command = new NpgsqlCommand(
            $"SELECT \"Id\" FROM \"{table}\" WHERE \"Id\" = ANY(@ids) ORDER BY \"Id\" {lockMode}", connection, holder._transaction);
        command.Parameters.AddWithValue("ids", ids);
        await using var reader = await command.ExecuteReaderAsync();
        var locked = 0;
        while (await reader.ReadAsync())
        {
            locked++;
        }

        Assert.Equal(ids.Length, locked);
        return holder;
    }

    /// <summary>
    /// Chờ tới khi có đủ số kết nối đang bị chặn bởi transaction này, tính cả chặn gián tiếp: request thứ hai thường chờ
    /// request thứ nhất chứ không chờ thẳng transaction này. Hỏi Postgres liên tục, không ngủ một khoảng cố định.
    /// </summary>
    public Task WaitUntilBlockingAsync(int expected, params Task[] mustStillBeRunning) =>
        WaitUntilBlockedByAsync(_observer, _connection.ProcessID, expected, mustStillBeRunning);

    /// <summary>Như <see cref="WaitUntilBlockingAsync"/> nhưng bên giữ khóa là backend bất kỳ (theo PID).</summary>
    public static async Task WaitUntilBlockedByAsync(
        NpgsqlConnection observer, int holderPid, int expected, params Task[] mustStillBeRunning)
    {
        const string sql = """
            WITH RECURSIVE blocked(pid) AS (
                SELECT @holder
                UNION
                SELECT a.pid FROM pg_stat_activity a JOIN blocked b ON b.pid = ANY(pg_blocking_pids(a.pid))
                WHERE a.datname = current_database()
            )
            SELECT count(*) - 1 FROM blocked
            """;

        var elapsed = Stopwatch.StartNew();
        long blocked = 0;
        while (elapsed.Elapsed < Timeout)
        {
            await using var command = new NpgsqlCommand(sql, observer);
            command.Parameters.AddWithValue("holder", holderPid);
            blocked = (long)(await command.ExecuteScalarAsync())!;
            if (blocked >= expected)
            {
                Assert.Equal(expected, blocked);
                return;
            }

            // Thao tác kết thúc sớm nghĩa là nó không hề chờ khóa: báo ngay thay vì đợi hết hạn.
            Assert.DoesNotContain(mustStillBeRunning, t => t.IsCompleted);
        }

        throw new TimeoutException($"Chỉ có {blocked}/{expected} kết nối bị chặn sau {Timeout.TotalSeconds} giây.");
    }

    /// <summary>Chạy SQL trong chính transaction đang giữ khóa (chưa có hiệu lực với phiên khác cho tới khi nhả khóa).</summary>
    public async Task ExecuteAsync(string sql, Guid userId)
    {
        await using var command = new NpgsqlCommand(sql, _connection, _transaction);
        command.Parameters.AddWithValue("id", userId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    public Task ReleaseAsync() => _transaction.CommitAsync();

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync(); // chưa commit thì rollback, nhả khóa để không treo test khác
        await _connection.DisposeAsync();
        await _observer.DisposeAsync();
    }
}
