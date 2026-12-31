using System.Text.Json;

namespace WinNotch;

public enum DiscordStatus { Offline, NeedsAuth, Ready }

public record CallState(DiscordStatus Status, bool InCall, bool Muted, bool Deafened);

public record DiscordNotification(string ChannelId, string Title, string Body, string? IconUrl)
{
    public static DiscordNotification? Parse(JsonElement data)
    {
        string? Text(string name) =>
            data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (Text("channel_id") is not { } channel) return null;
        var icon = Text("icon_url");
        return new(channel, Text("title") ?? "Discord", Text("body") ?? "",
            icon?.StartsWith("https://cdn.discordapp.com/", StringComparison.Ordinal) == true ? icon : null);
    }
}

/// <summary>Voice controls and notifications of the running Discord app. Events come from background threads.</summary>
public class DiscordClient
{
    static readonly CallState Offline = new(DiscordStatus.Offline, false, false, false);

    readonly string _clientId, _pipePrefix;
    readonly Func<Task<string?>> _storedToken;
    readonly Func<DiscordIpc, Task<string>> _authorize;
    readonly TimeSpan _retryDelay;
    readonly object _lock = new();
    DiscordIpc? _ipc;
    int _connecting;

    public CallState State { get; private set; } = Offline;

    /// <summary>State changed; read <see cref="State"/> for the latest value.</summary>
    public event Action? Changed;
    public event Action<DiscordNotification>? NotificationReceived;

    public DiscordClient(string clientId, Func<Task<string?>> storedToken, Func<DiscordIpc, Task<string>> authorize,
        string pipePrefix, TimeSpan retryDelay) =>
        (_clientId, _storedToken, _authorize, _pipePrefix, _retryDelay) = (clientId, storedToken, authorize, pipePrefix, retryDelay);

    /// <summary>Stays connected to Discord until cancelled, whether Discord is started, closed or restarted.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var ipc = await DiscordIpc.ConnectAsync(_clientId, ct, _pipePrefix);
                ipc.EventReceived += OnEvent;
                _ipc = ipc;
                if (await _storedToken() is not { } token || !await TryAuthenticateAsync(ipc, token))
                    Update(s => s with { Status = DiscordStatus.NeedsAuth });
                await ipc.Completion.WaitAsync(ct);
            }
            catch (Exception) { /* Discord closed, network down...: every case is handled by trying again */ }
            _ipc = null;
            Update(_ => Offline);
            try { await Task.Delay(_retryDelay, ct); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>Opens Discord's consent window. Only call this from a user click.</summary>
    public async Task ConnectAccountAsync()
    {
        if (_ipc is not { } ipc || Interlocked.Exchange(ref _connecting, 1) == 1) return;
        try { await TryAuthenticateAsync(ipc, await _authorize(ipc)); }
        catch (Exception) { /* refused, timed out or disconnected: the button stays available */ }
        finally { _connecting = 0; }
    }

    async Task<bool> TryAuthenticateAsync(DiscordIpc ipc, string token)
    {
        try { await ipc.SendAsync("AUTHENTICATE", new { access_token = token }); }
        catch (DiscordRpcException) { return false; }

        await ipc.SendAsync("SUBSCRIBE", new { }, "VOICE_SETTINGS_UPDATE");
        await ipc.SendAsync("SUBSCRIBE", new { }, "VOICE_CHANNEL_SELECT");
        try { await ipc.SendAsync("SUBSCRIBE", new { }, "NOTIFICATION_CREATE"); }
        catch (DiscordRpcException) { /* call controls still work without notifications */ }

        var voice = await ipc.SendAsync("GET_VOICE_SETTINGS", new { });
        var channel = await ipc.SendAsync("GET_SELECTED_VOICE_CHANNEL", new { });
        Update(s => WithVoice(s, voice) with
        {
            Status = DiscordStatus.Ready,
            InCall = channel.ValueKind == JsonValueKind.Object,
        });
        return true;
    }

    // Like Discord: being deafened implies being muted, so turning the mic back on clears both.
    public Task ToggleMuteAsync() =>
        State.Deafened ? SetVoiceAsync(new { mute = false, deaf = false }) : SetVoiceAsync(new { mute = !State.Muted });

    public Task ToggleDeafenAsync() => SetVoiceAsync(new { deaf = !State.Deafened });

    public async Task HangUpAsync()
    {
        if (await TrySendAsync("SELECT_VOICE_CHANNEL", new { channel_id = (string?)null }) != null)
            Update(s => s with { InCall = false });
    }

    public Task OpenChannelAsync(string channelId) => TrySendAsync("SELECT_TEXT_CHANNEL", new { channel_id = channelId });

    async Task SetVoiceAsync(object args)
    {
        if (await TrySendAsync("SET_VOICE_SETTINGS", args) is { } voice) Update(s => WithVoice(s, voice));
    }

    /// <returns>Null when Discord refused or is gone; the displayed state then stays what Discord last said.</returns>
    async Task<JsonElement?> TrySendAsync(string cmd, object args)
    {
        if (_ipc is not { } ipc) return null;
        try { return await ipc.SendAsync(cmd, args); }
        catch (Exception e) when (e is DiscordRpcException or System.IO.IOException or TimeoutException) { return null; }
    }

    void OnEvent(string evt, JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return;
        if (evt == "VOICE_SETTINGS_UPDATE") Update(s => WithVoice(s, data));
        else if (evt == "VOICE_CHANNEL_SELECT")
            Update(s => s with { InCall = data.TryGetProperty("channel_id", out var id) && id.ValueKind == JsonValueKind.String });
        else if (evt == "NOTIFICATION_CREATE" && DiscordNotification.Parse(data) is { } notification)
            NotificationReceived?.Invoke(notification);
    }

    static CallState WithVoice(CallState state, JsonElement voice) => state with
    {
        Muted = Flag(voice, "mute") ?? state.Muted,
        Deafened = Flag(voice, "deaf") ?? state.Deafened,
    };

    static bool? Flag(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;

    void Update(Func<CallState, CallState> change)
    {
        lock (_lock)
        {
            var next = change(State);
            if (next == State) return;
            State = next;
        }
        Changed?.Invoke();
    }
}
