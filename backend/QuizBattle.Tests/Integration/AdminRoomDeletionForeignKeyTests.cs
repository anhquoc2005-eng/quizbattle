using Npgsql;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Danh sách khóa của RoomDeletionLock dựa vào việc xóa phòng lan tới những bảng nào. Các test này đọc FK thật từ
/// pg_constraint: thêm, bớt hoặc đổi FK mà chưa xem lại thì test đỏ.
/// <para>
/// Khi test đỏ, đừng chỉ sửa danh sách. Hãy xem: có bảng nào bị sửa từ HAI lần trở lên trên cùng một dòng không (Postgres sẽ
/// kiểm lại MỌI FK của dòng đó và lấy KEY SHARE trên các bảng nó trỏ tới)? FK mới có làm luồng khác giữ Users rồi chờ dòng sắp
/// bị xóa không? Nếu có, cập nhật RoomDeletionLock và plan.md (mục Xóa phòng), và thêm test đồng thời.
/// </para>
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminRoomDeletionForeignKeyTests(DatabaseFixture fixture)
{
    // Mọi FK trỏ tới các bảng bị xóa theo phòng. Gồm cả Answers và mọi kiểu ON DELETE: FK RESTRICT mới sẽ làm xóa phòng báo lỗi.
    private static readonly string[] ExpectedForeignKeys =
    [
        "Answers.PlayerId -> Players CASCADE",
        "Answers.QuestionId -> Questions CASCADE",
        "CoinTransactions.RoomId -> Rooms SET NULL",
        "MatchRewards.PlayerId -> Players SET NULL",
        "MatchRewards.RoomId -> Rooms SET NULL",
        "Players.RoomId -> Rooms CASCADE",
        "PracticeAnswers.QuestionId -> Questions SET NULL",
        "PracticeSessions.RoomId -> Rooms SET NULL",
        "Questions.RoomId -> Rooms CASCADE",
    ];

    [RequiresDatabaseFact]
    public async Task ForeignKeysTouchedByRoomDeletion_MatchReviewedList()
    {
        await using var connection = await OpenAsync();

        Assert.Equal(ExpectedForeignKeys, await ReadForeignKeysAsync(connection));
    }

    [RequiresDatabaseFact]
    public async Task OnlyMatchRewardsIsUpdatedTwice_AndItsOnlyOtherForeignKeyIsUsers()
    {
        await using var connection = await OpenAsync();

        var updatedTwice = (await ReadForeignKeysAsync(connection))
            .Where(fk => fk.EndsWith(" SET NULL", StringComparison.Ordinal))
            .GroupBy(fk => fk.Split('.')[0])
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);
        Assert.Equal(["MatchRewards"], updatedTwice);

        // Mọi FK của bảng bị sửa hai lần đều bị kiểm lại, nên mọi bảng nó trỏ tới đều có thể bị khóa.
        var outgoing = await ReadAsync(connection, """
            SELECT confrelid::regclass::text FROM pg_constraint
            WHERE contype = 'f' AND conrelid = '"MatchRewards"'::regclass
            """);
        Assert.Equal(["Players", "Rooms", "Users"], outgoing.Select(t => t.Trim('"')).Order(StringComparer.Ordinal));
    }

    [RequiresDatabaseFact]
    public async Task NewForeignKeyToRoom_IsDetected()
    {
        // Chứng minh câu đọc catalog nhạy: thêm thử một FK trong transaction rồi rollback.
        await using var connection = await OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var create = new NpgsqlCommand(
            """CREATE TABLE "ProbeNotes" ("Id" uuid PRIMARY KEY, "RoomId" uuid REFERENCES "Rooms" ("Id") ON DELETE SET NULL)""",
            connection, transaction))
        {
            await create.ExecuteNonQueryAsync();
        }

        var found = await ReadForeignKeysAsync(connection);
        await transaction.RollbackAsync();

        Assert.Equal(["ProbeNotes.RoomId -> Rooms SET NULL"], found.Except(ExpectedForeignKeys));
    }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<string[]> ReadForeignKeysAsync(NpgsqlConnection connection)
    {
        var rows = await ReadAsync(connection, """
            SELECT source.relname || '.' || string_agg(a.attname, ',' ORDER BY a.attnum) || ' -> ' || target.relname || ' ' ||
                   CASE c.confdeltype WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT'
                                      WHEN 'r' THEN 'RESTRICT' ELSE 'NO ACTION' END
            FROM pg_constraint c
            JOIN pg_class source ON source.oid = c.conrelid
            JOIN pg_class target ON target.oid = c.confrelid
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY(c.conkey)
            WHERE c.contype = 'f' AND target.relname IN ('Rooms', 'Players', 'Questions', 'Answers')
            GROUP BY c.oid, source.relname, target.relname, c.confdeltype
            """);
        return rows.Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<List<string>> ReadAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
