using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuizBattle.Api.Hubs;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Phần dùng chung của các lớp test tra cứu và xóa phòng qua HTTP.</summary>
public abstract class AdminRoomTestBase(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    protected sealed record TestRoom(Guid Id, string Code, Guid QuestionId);

    protected static Task<HttpResponseMessage> DeleteRoomAsync(HttpClient client, string code, Guid? requestId = null) =>
        client.DeleteAsync($"/api/admin/rooms/{code}?requestId={requestId ?? Guid.NewGuid()}");

    /// <summary>Client của host khác (cùng DB và khóa JWT) mang token của client có sẵn.</summary>
    protected static HttpClient ClientFor(WebApplicationFactory<Program> host, HttpClient original)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = original.DefaultRequestHeaders.Authorization;
        return client;
    }

    /// <summary>
    /// Chạy bên thứ nhất tới khi nó bị holder chặn, rồi bên thứ hai tới khi cả hai đều bị chặn, rồi nhả. Trả kết quả theo thứ
    /// tự (lệnh xóa, luồng kia), không phụ thuộc bên nào chạy trước.
    /// </summary>
    protected static async Task<(HttpResponseMessage Delete, T Other)> RunOrderedAsync<T>(
        UserRowHolder holder, bool deleteFirst, Func<Task<HttpResponseMessage>> delete, Func<Task<T>> other)
    {
        Task<HttpResponseMessage> deleting;
        Task<T> otherRunning;
        if (deleteFirst)
        {
            deleting = Task.Run(delete);
            await holder.WaitUntilBlockingAsync(1, deleting);
            otherRunning = Task.Run(other);
        }
        else
        {
            otherRunning = Task.Run(other);
            await holder.WaitUntilBlockingAsync(1, otherRunning);
            deleting = Task.Run(delete);
        }

        await holder.WaitUntilBlockingAsync(2, deleting, otherRunning);
        await holder.ReleaseAsync();
        return (await deleting, await otherRunning);
    }

    protected static string OrderName(bool deleteFirst) => deleteFirst ? "xóa trước" : "xóa sau";

    protected static void AssertStatus(int round, bool deleteFirst, HttpStatusCode expected, HttpResponseMessage response) =>
        Assert.True(
            response.StatusCode == expected,
            $"Vòng {round + 1} ({OrderName(deleteFirst)}), {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}: cần {(int)expected}, nhận {(int)response.StatusCode}");

    protected static string TokenOf(HttpClient client) => client.DefaultRequestHeaders.Authorization!.Parameter!;

    protected async Task<TestRoom> SeedRoomAsync(Guid hostId, RoomStatus status)
    {
        var now = DateTimeOffset.UtcNow;
        var room = new Room
        {
            Id = Guid.NewGuid(), Code = "R" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant(), HostUserId = hostId,
            Topic = "Chủ đề", Status = status, CreatedAt = now,
        };
        var question = new Question
        {
            Id = Guid.NewGuid(), RoomId = room.Id, OrderIndex = 0, Text = "Câu bí mật", Options = ["A", "B", "C", "D"],
            CorrectIndex = 0, ReviewStatus = QuestionReviewStatus.Approved,
        };
        await using var db = Fixture.CreateContext();
        db.Rooms.Add(room);
        db.Questions.Add(question);
        await db.SaveChangesAsync();
        return new TestRoom(room.Id, room.Code, question.Id);
    }

    protected async Task<RoomStatus?> GetStatusAsync(Guid roomId)
    {
        await using var db = Fixture.CreateContext();
        return await db.Rooms.Where(r => r.Id == roomId).Select(r => (RoomStatus?)r.Status).SingleOrDefaultAsync();
    }

    protected async Task<List<AdminAction>> GetActionsAsync(Guid requestId)
    {
        await using var db = Fixture.CreateContext();
        return await db.AdminActions.AsNoTracking().Where(a => a.RequestId == requestId).ToListAsync();
    }

    protected static void AssertRoomDeletedEvent(JsonElement payload)
    {
        Assert.Equal("JoinRoom", payload.GetProperty("method").GetString());
        Assert.Equal("not_found", payload.GetProperty("code").GetString());
        Assert.Equal("Phòng đã bị quản trị viên xóa.", payload.GetProperty("message").GetString());
    }

    /// <summary>
    /// Chứng minh KHÔNG có sự kiện Error mà không phải chờ một khoảng thời gian: gửi thêm một sự kiện mốc tới cùng group.
    /// SignalR giữ đúng thứ tự trên một kết nối, nên nhận được mốc mà chưa có Error nghĩa là trước đó không có Error nào.
    /// </summary>
    protected static async Task AssertNoErrorSentAsync(WebApplicationFactory<Program> host, string roomCode, HubTestClient listener)
    {
        var hub = host.Services.GetRequiredService<IHubContext<GameHub>>();
        await hub.Clients.Group(roomCode).SendAsync(GameHubEvents.GAME_ENDED, new { marker = true });
        Assert.True((await listener.WaitForAsync(GameHubEvents.GAME_ENDED)).GetProperty("marker").GetBoolean());
        Assert.False(listener.HasPending(GameHubEvents.ERROR));
    }
}
