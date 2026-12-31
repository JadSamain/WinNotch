using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace WinNotch;

public class DiscordRpcException : Exception
{
    public int Code { get; }
    public DiscordRpcException(JsonElement error) : base(error.GetProperty("message").GetString()) =>
        Code = error.GetProperty("code").GetInt32();
}

/// <summary>One connection to the local Discord client. A lost connection always surfaces as an IOException.</summary>
public sealed class DiscordIpc : IAsyncDisposable
{
    const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4;
    const int MaxFrame = 16 * 1024 * 1024;
    static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    readonly NamedPipeClientStream _pipe;
    readonly SemaphoreSlim _writing = new(1);
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    volatile bool _closed;

    /// <summary>Raised on a background thread with the event name and its data.</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>Completes, never fails, when the connection ends.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    DiscordIpc(NamedPipeClientStream pipe) => _pipe = pipe;

    public static async Task<DiscordIpc> ConnectAsync(string clientId, CancellationToken ct, string pipePrefix = "discord-ipc-")
    {
        var ipc = new DiscordIpc(await OpenPipeAsync(pipePrefix, ct));
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(DefaultTimeout);
            await ipc.WriteAsync(Handshake, new { v = 1, client_id = clientId });
            var (op, json) = await ipc.ReadAsync(limit.Token);
            if (op == Close) throw new DiscordRpcException(json);
            ipc.Completion = Task.Run(ipc.ReadLoopAsync);
            return ipc;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ipc._pipe.Dispose();
            throw new IOException("Discord did not answer the handshake.");
        }
        catch
        {
            ipc._pipe.Dispose();
            throw;
        }
    }

    static async Task<NamedPipeClientStream> OpenPipeAsync(string prefix, CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", prefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(0, ct);
                return pipe;
            }
            catch (Exception e)
            {
                pipe.Dispose();
                if (e is not (TimeoutException or IOException or UnauthorizedAccessException)) throw;
            }
        }
        throw new IOException("Discord is not running.");
    }

    public async Task<JsonElement> SendAsync(string cmd, object args, string? evt = null, TimeSpan? timeout = null)
    {
        var nonce = Guid.NewGuid().ToString();
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[nonce] = reply;
        try
        {
            if (_closed) throw new IOException("Discord disconnected.");
            await WriteAsync(Frame, new { cmd, args, evt, nonce });
            return await reply.Task.WaitAsync(timeout ?? DefaultTimeout);
        }
        catch (ObjectDisposedException e) { throw new IOException("Discord disconnected.", e); }
        finally { _pending.TryRemove(nonce, out _); }
    }

    async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                var (op, json) = await ReadAsync(CancellationToken.None);
                if (op == Close) break;
                if (op == Ping) await WriteAsync(Pong, json);
                if (op == Frame) Dispatch(json);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or JsonException) { }
        finally
        {
            _closed = true;
            _pipe.Dispose();
            foreach (var reply in _pending.Values) reply.TrySetException(new IOException("Discord disconnected."));
        }
    }

    void Dispatch(JsonElement json)
    {
        var evt = Text(json, "evt");
        json.TryGetProperty("data", out var data);
        if (Text(json, "nonce") is { } nonce)
        {
            if (!_pending.TryGetValue(nonce, out var reply)) return; // timed out meanwhile
            if (evt == "ERROR") reply.TrySetException(new DiscordRpcException(data));
            else reply.TrySetResult(data);
        }
        else if (evt != null) EventReceived?.Invoke(evt, data);
    }

    static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    async Task WriteAsync(int op, object payload)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload);
        var frame = new byte[8 + body.Length];
        BitConverter.TryWriteBytes(frame, op);
        BitConverter.TryWriteBytes(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await _writing.WaitAsync();
        try { await _pipe.WriteAsync(frame); }
        catch (InvalidOperationException e) { throw new IOException("Discord disconnected.", e); }
        finally { _writing.Release(); }
    }

    async Task<(int Op, JsonElement Json)> ReadAsync(CancellationToken ct)
    {
        var header = await ReadBytesAsync(8, ct);
        int op = BitConverter.ToInt32(header, 0), length = BitConverter.ToInt32(header, 4);
        if (length is < 0 or > MaxFrame) throw new IOException($"Invalid frame length: {length}.");
        return (op, JsonSerializer.Deserialize<JsonElement>(await ReadBytesAsync(length, ct)));
    }

    async Task<byte[]> ReadBytesAsync(int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        for (var read = 0; read < count;)
        {
            var n = await _pipe.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        return buffer;
    }

    public async ValueTask DisposeAsync()
    {
        _pipe.Dispose();
        await Completion;
    }
}
