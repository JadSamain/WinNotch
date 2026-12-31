using System.IO;
using System.Text;
using System.Text.Json;

namespace WinNotch.Tests;

public sealed class DiscordIpcTests : IDisposable
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    readonly FakeDiscord _discord = new();

    Task<DiscordIpc> Connect(string id = "123") => DiscordIpc.ConnectAsync(id, default, _discord.Prefix);
    public void Dispose() => _discord.Dispose();

    [Fact]
    public async Task Handshake_sends_opcode_0_with_byte_length()
    {
        await using var ipc = await Connect("é");
        var (op, length, json) = _discord.Received.Single();
        Assert.Equal(0, op);
        Assert.Equal(Encoding.UTF8.GetByteCount(json), length);
        var sent = JsonSerializer.Deserialize<JsonElement>(json);
        Assert.Equal(1, sent.GetProperty("v").GetInt32());
        Assert.Equal("é", sent.GetProperty("client_id").GetString());
    }

    [Fact]
    public async Task Replies_are_matched_by_nonce()
    {
        var waiting = new List<JsonElement>();
        _discord.Reply = (cmd, request) =>
        {
            waiting.Add(request);
            if (waiting.Count < 2) return null;
            _ = Task.Run(async () =>
            {
                await _discord.AnswerAsync(waiting[1], new { n = 2 });
                await _discord.AnswerAsync(waiting[0], new { n = 1 });
            });
            return null;
        };
        await using var ipc = await Connect();
        var first = ipc.SendAsync("A", new { });
        var second = ipc.SendAsync("B", new { });
        Assert.Equal(1, (await first).GetProperty("n").GetInt32());
        Assert.Equal(2, (await second).GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task Error_reply_throws()
    {
        _discord.Reply = (_, _) => new FakeDiscord.Error(4006, "Not authenticated");
        await using var ipc = await Connect();
        Assert.Equal(4006, (await Assert.ThrowsAsync<DiscordRpcException>(() => ipc.SendAsync("A", new { }))).Code);
    }

    [Fact]
    public async Task Close_frame_during_handshake_throws()
    {
        _discord.HandshakeAnswer = (2, "{\"code\":4000,\"message\":\"Invalid Client ID\"}");
        Assert.Equal(4000, (await Assert.ThrowsAsync<DiscordRpcException>(() => Connect())).Code);
    }

    [Fact]
    public async Task Ping_is_answered_with_pong()
    {
        await using var ipc = await Connect();
        await _discord.SendAsync(3, "{\"a\":1}");
        for (var i = 0; i < 500 && _discord.Received.All(f => f.Op != 4); i++) await Task.Delay(10);
        Assert.Contains(_discord.Received, f => f.Op == 4 && f.Json == "{\"a\":1}");
    }

    [Fact]
    public async Task Events_are_raised()
    {
        await using var ipc = await Connect();
        var seen = new TaskCompletionSource<string>();
        ipc.EventReceived += (evt, data) => seen.TrySetResult($"{evt} {data.GetProperty("x")}");
        await _discord.EventAsync("SOMETHING", new { x = 7 });
        Assert.Equal("SOMETHING 7", await seen.Task.WaitAsync(Limit));
    }

    [Fact]
    public async Task Dropped_pipe_fails_pending_requests_and_completes()
    {
        _discord.Reply = (_, _) => null;
        await using var ipc = await Connect();
        var pending = ipc.SendAsync("A", new { });
        _discord.Dispose();
        await Assert.ThrowsAnyAsync<IOException>(() => pending.WaitAsync(Limit));
        await ipc.Completion.WaitAsync(Limit);
        await Assert.ThrowsAnyAsync<IOException>(() => ipc.SendAsync("B", new { }));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(16 * 1024 * 1024 + 1)]
    public async Task Oversized_frame_is_rejected(int length)
    {
        await using var ipc = await Connect();
        await _discord.SendRawAsync(1, length, Array.Empty<byte>());
        await ipc.Completion.WaitAsync(Limit);
    }

    [Fact]
    public async Task Missing_discord_throws_io_exception() =>
        await Assert.ThrowsAnyAsync<IOException>(() => DiscordIpc.ConnectAsync("1", default, "no-such-discord-"));
}
