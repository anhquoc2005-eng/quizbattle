using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.WebUtilities;
using QuizBattle.Api.Hubs;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>
/// Kết nối SignalR thật tới host của test qua WebSocket. BẮT BUỘC WebSocket: với Long Polling, mỗi request đều xác thực lại
/// nên test "bị khóa giữa chừng" vẫn xanh dù hub không kiểm gì. SkipNegotiation làm client không thể đổi sang transport khác.
/// JWT nằm trong query access_token, đúng như trình duyệt gửi khi mở WebSocket.
/// </summary>
public sealed class HubTestClient : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly string[] Events =
    [
        GameHubEvents.ROOM_STATE, GameHubEvents.QUESTION_STARTED, GameHubEvents.QUESTION_ENDED, GameHubEvents.GAME_ENDED,
        GameHubEvents.ERROR,
    ];

    private readonly ConcurrentDictionary<string, Channel<JsonElement>> _received = new();
    private int _webSocketsOpened;

    private HubTestClient(WebApplicationFactory<Program> host, string? accessToken)
    {
        var server = host.Server;
        Connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "hubs/game"), options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
                options.WebSocketFactory = async (context, cancellationToken) =>
                {
                    var uri = accessToken is null
                        ? context.Uri
                        : new Uri(QueryHelpers.AddQueryString(context.Uri.ToString(), "access_token", accessToken));
                    var socket = await server.CreateWebSocketClient().ConnectAsync(uri, cancellationToken);
                    Interlocked.Increment(ref _webSocketsOpened);
                    return socket;
                };
            })
            .Build();

        // Đăng ký trước khi kết nối để không lỡ sự kiện nào.
        foreach (var name in Events)
        {
            var channel = _received[name] = Channel.CreateUnbounded<JsonElement>();
            Connection.On<JsonElement>(name, payload => channel.Writer.TryWrite(payload));
        }
    }

    public HubConnection Connection { get; }

    /// <summary>Mở kết nối; ném lỗi nếu server từ chối. Không truyền token nghĩa là kết nối ẩn danh.</summary>
    public static async Task<HubTestClient> ConnectAsync(WebApplicationFactory<Program> host, string? accessToken = null)
    {
        var client = new HubTestClient(host, accessToken);
        try
        {
            await client.Connection.StartAsync().WaitAsync(Timeout);
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }

        Assert.Equal(1, client._webSocketsOpened); // đang chạy trên đúng một WebSocket
        return client;
    }

    public Task InvokeAsync(string method, params object?[] args) => Connection.InvokeCoreAsync(method, args).WaitAsync(Timeout);

    public Task<JsonElement> InvokeWithResultAsync(string method, params object?[] args) =>
        Connection.InvokeCoreAsync<JsonElement>(method, args).WaitAsync(Timeout);

    public async Task JoinAsync(string roomCode, string? sessionToken = null)
    {
        await InvokeAsync("JoinRoom", roomCode, sessionToken);
        await WaitForAsync(GameHubEvents.ROOM_STATE);
    }

    /// <summary>Lấy sự kiện kế tiếp theo tên; quá hạn thì lỗi chứ không treo.</summary>
    public async Task<JsonElement> WaitForAsync(string eventName)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            return await _received[eventName].Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"Không nhận được sự kiện {eventName} sau {Timeout.TotalSeconds} giây.");
        }
    }

    public bool HasPending(string eventName) => _received[eventName].Reader.TryPeek(out _);

    public ValueTask DisposeAsync() => Connection.DisposeAsync();
}
