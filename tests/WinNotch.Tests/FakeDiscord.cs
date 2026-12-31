using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace WinNotch.Tests;

/// <summary>Speaks Discord's side of the local pipe. Frames are built by hand so they check the real encoder.</summary>
sealed class FakeDiscord : IDisposable
{
    public record Error(int Code, string Message);

    readonly NamedPipeServerStream _pipe;
    public ConcurrentQueue<(int Op, int Length, string Json)> Received { get; } = new();
    public string Prefix { get; }

    /// <summary>Data to answer to a command, an Error, or null to stay silent.</summary>
    public Func<string, JsonElement, object?> Reply { get; set; } = (_, _) => new { };
    public (int Op, string Json) HandshakeAnswer { get; set; } = (1, "{\"cmd\":\"DISPATCH\",\"evt\":\"READY\",\"data\":{\"v\":1}}");

    public FakeDiscord(string? prefix = null)
    {
        Prefix = prefix ?? $"fake-discord-{Guid.NewGuid():N}-";
        _pipe = new(Prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536);
        _ = Task.Run(ServeAsync);
    }

    public IEnumerable<JsonElement> Commands(string cmd) => Received.Where(f => f.Op == 1)
        .Select(f => JsonSerializer.Deserialize<JsonElement>(f.Json)).Where(j => j.GetProperty("cmd").GetString() == cmd);

    public Task EventAsync(string evt, object? data) =>
        SendAsync(1, JsonSerializer.Serialize(new { cmd = "DISPATCH", evt, data }));

    public async Task SendAsync(int op, string json)
    {
        var body = System.Text.Encoding.UTF8.GetBytes(json);
        await SendRawAsync(op, body.Length, body);
    }

    public async Task SendRawAsync(int op, int length, byte[] body) =>
        await _pipe.WriteAsync(BitConverter.GetBytes(op).Concat(BitConverter.GetBytes(length)).Concat(body).ToArray());

    async Task ServeAsync()
    {
        try
        {
            await _pipe.WaitForConnectionAsync();
            while (true)
            {
                var header = await ReadAsync(8);
                int op = BitConverter.ToInt32(header, 0), length = BitConverter.ToInt32(header, 4);
                var json = System.Text.Encoding.UTF8.GetString(await ReadAsync(length));
                Received.Enqueue((op, length, json));
                if (op == 0) await SendAsync(HandshakeAnswer.Op, HandshakeAnswer.Json);
                if (op != 1) continue;
                var request = JsonSerializer.Deserialize<JsonElement>(json);
                var cmd = request.GetProperty("cmd").GetString()!;
                if (Reply(cmd, request) is { } data) await AnswerAsync(request, data);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    public Task AnswerAsync(JsonElement request, object data) => SendAsync(1, JsonSerializer.Serialize(new
    {
        cmd = request.GetProperty("cmd").GetString(),
        evt = data is Error ? "ERROR" : null,
        nonce = request.GetProperty("nonce").GetString(),
        data = data is Error e ? new { code = e.Code, message = e.Message } : data is JsonNull ? null : data,
    }));

    public record JsonNull;

    async Task<byte[]> ReadAsync(int count)
    {
        var buffer = new byte[count];
        for (var read = 0; read < count;)
        {
            var n = await _pipe.ReadAsync(buffer.AsMemory(read));
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        return buffer;
    }

    public void Dispose() => _pipe.Dispose();
}
