using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using QuizBattle.Infrastructure.Persistence;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Đếm lỗi deadlock (40P01) ngay tại lệnh SQL, nên không bỏ sót lỗi bị EF bọc lại, bị bắt hay bị API đổi thành 500.
/// Test CrossAdmins_TargetOnlyLock_Deadlocks chứng minh bộ đếm này thật sự bắt được deadlock.
/// </summary>
public sealed class DeadlockCounter : DbCommandInterceptor
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Record(eventData.Exception);
        return base.CommandFailedAsync(command, eventData, cancellationToken);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
    {
        Record(eventData.Exception);
        base.CommandFailed(command, eventData);
    }

    /// <summary>Gọi TRƯỚC khi kiểm kết quả của vòng, để deadlock báo ra đúng là deadlock chứ không phải "sai mã lỗi".</summary>
    public void AssertNone(int round) =>
        Assert.True(Count == 0, $"Vòng {round + 1}: có {Count} lỗi deadlock 40P01");

    private void Record(Exception exception)
    {
        if (exception is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected })
        {
            Interlocked.Increment(ref _count);
        }
    }
}

public static class ConcurrencyTestSupport
{
    /// <summary>Số vòng tối thiểu của mỗi test đồng thời ở bản không mutation.</summary>
    public const int Rounds = 20;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public static AppDbContext CreateContext(DatabaseFixture fixture, DeadlockCounter deadlocks) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).AddInterceptors(deadlocks).Options);

    /// <summary>Hook chờ đủ các bên cùng tới điểm hẹn; quá hạn thì ném lỗi chứ không treo test.</summary>
    public static Func<Task> MeetAt(Barrier barrier) => () =>
        barrier.SignalAndWait(Timeout) ? Task.CompletedTask : throw new TimeoutException("Các giao dịch không gặp nhau ở barrier.");
}

/// <summary>
/// Một transaction của test giữ khóa các dòng Users, để các thao tác cần thử chắc chắn đã chạy tới câu khóa rồi mới được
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

    public static async Task<UserRowHolder> LockAsync(DatabaseFixture fixture, params Guid[] userIds)
    {
        var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var observer = new NpgsqlConnection(fixture.ConnectionString);
        await observer.OpenAsync();
        var holder = new UserRowHolder(connection, observer, await connection.BeginTransactionAsync());

        await using var command = new NpgsqlCommand(
            "SELECT \"Id\" FROM \"Users\" WHERE \"Id\" = ANY(@ids) ORDER BY \"Id\" FOR UPDATE", connection, holder._transaction);
        command.Parameters.AddWithValue("ids", userIds);
        await using var reader = await command.ExecuteReaderAsync();
        var locked = 0;
        while (await reader.ReadAsync())
        {
            locked++;
        }

        Assert.Equal(userIds.Length, locked);
        return holder;
    }

    /// <summary>
    /// Chờ tới khi có đủ số kết nối đang bị chặn bởi transaction này, tính cả chặn gián tiếp: request thứ hai thường chờ
    /// request thứ nhất chứ không chờ thẳng transaction này. Hỏi Postgres liên tục, không ngủ một khoảng cố định.
    /// </summary>
    public async Task WaitUntilBlockingAsync(int expected, params Task[] mustStillBeRunning)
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
            await using var command = new NpgsqlCommand(sql, _observer);
            command.Parameters.AddWithValue("holder", _connection.ProcessID);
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
