using System.IO;
using System.Text.Json;

namespace WinNotch;

public enum DiscordStatus { Offline, NeedsAuth, Ready }

public record CallMember(string Id, string Name, string Avatar, bool Speaking);

/// <param name="Since">When the call was first seen: Discord does not tell when it was joined.</param>
public record CallState(DiscordStatus Status, bool Muted, bool Deafened,
    string? ChannelId, DateTimeOffset? Since, IReadOnlyList<CallMember> Members)
{
    public bool InCall => ChannelId != null;
    public CallState WithoutCall() => this with { ChannelId = null, Since = null, Members = Array.Empty<CallMember>() };
}

public record DiscordNotification(string ChannelId, string Title, string Body, string? IconUrl)
{
    public static DiscordNotification? Parse(JsonElement data)
    {
        string? Text(string name) => DiscordClient.Text(data, name);
        if (Text("channel_id") is not { } channel) return null;
        var icon = Text("icon_url");
        return new(channel, Text("title") ?? "Discord", Text("body") ?? "",
            icon?.StartsWith("https://cdn.discordapp.com/", StringComparison.Ordinal) == true ? icon : null);
    }
}

/// <summary>Voice controls and notifications of the running Discord app. Events come from background threads.</summary>
public class DiscordClient
{
    static readonly CallState Offline = new(DiscordStatus.Offline, false, false, null, null, Array.Empty<CallMember>());
    static readonly string[] ChannelEvents =
        { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" };

    readonly string _clientId, _pipePrefix;
    readonly Func<Task<string?>> _storedToken;
    readonly Func<DiscordIpc, Task<string>> _authorize;
    readonly TimeSpan _retryDelay;
    readonly object _lock = new();
    readonly SemaphoreSlim _refreshing = new(1);
    DiscordIpc? _ipc;
    string? _followed; // channel whose events are subscribed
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
                ipc.EventReceived += (evt, data) => OnEvent(ipc, evt, data);
                _ipc = ipc;
                _followed = null;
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
        Update(s => WithVoice(s, voice));
        await RefreshCallAsync(ipc);
        Update(s => s with { Status = DiscordStatus.Ready });
        return true;
    }

    /// <summary>Reads the current call again. Discord's answer is complete, so one path covers joins, leaves and switches.</summary>
    async Task RefreshCallAsync(DiscordIpc ipc)
    {
        await _refreshing.WaitAsync();
        try
        {
            while (true)
            {
                var channel = await ipc.SendAsync("GET_SELECTED_VOICE_CHANNEL", new { });
                var id = channel.ValueKind == JsonValueKind.Object ? Text(channel, "id") : null;
                if (ipc != _ipc) return;
                Update(s => id == null ? s.WithoutCall() : s with
                {
                    ChannelId = id,
                    Since = s.ChannelId == id ? s.Since : DateTimeOffset.UtcNow,
                    Members = MembersOf(channel, s.Members),
                });
                if (id == null || id == _followed) return;
                var previous = _followed;
                foreach (var evt in ChannelEvents)
                {
                    // One refused event must not cost the others.
                    if (previous != null)
                        try { await ipc.SendAsync("UNSUBSCRIBE", new { channel_id = previous }, evt); } catch (DiscordRpcException) { }
                    try { await ipc.SendAsync("SUBSCRIBE", new { channel_id = id }, evt); } catch (DiscordRpcException) { }
                }
                _followed = id;
                // Read once more: someone may have joined before the subscription was active.
            }
        }
        catch (Exception e) when (e is DiscordRpcException or IOException or TimeoutException) { /* keep what is displayed */ }
        finally { _refreshing.Release(); }
    }

    static CallMember[] MembersOf(JsonElement channel, IReadOnlyList<CallMember> known)
    {
        if (!channel.TryGetProperty("voice_states", out var states) || states.ValueKind != JsonValueKind.Array)
            return Array.Empty<CallMember>();
        return states.EnumerateArray().Select(state =>
        {
            var user = state.GetProperty("user");
            var id = Text(user, "id") ?? "";
            var avatar = Text(user, "avatar") is { } hash ? $"avatars/{id}/{hash}.png?size=64"
                : $"embed/avatars/{(ulong.TryParse(id, out var n) ? (n >> 22) % 6 : 0)}.png";
            return new CallMember(id, Text(state, "nick") ?? Text(user, "username") ?? "?",
                "https://cdn.discordapp.com/" + avatar, known.Any(m => m.Id == id && m.Speaking));
        }).ToArray();
    }

    // Like Discord: being deafened implies being muted, so turning the mic back on clears both.
    public Task ToggleMuteAsync() =>
        State.Deafened ? SetVoiceAsync(new { mute = false, deaf = false }) : SetVoiceAsync(new { mute = !State.Muted });

    public Task ToggleDeafenAsync() => SetVoiceAsync(new { deaf = !State.Deafened });

    public async Task HangUpAsync()
    {
        if (await TrySendAsync("SELECT_VOICE_CHANNEL", new { channel_id = (string?)null }) != null)
            Update(s => s.WithoutCall());
    }

    /// <returns>A link that brings Discord to the front on that conversation.</returns>
    public async Task<string> OpenChannelAsync(string channelId)
    {
        var channel = await TrySendAsync("SELECT_TEXT_CHANNEL", new { channel_id = channelId });
        var guild = channel is { } found ? Text(found, "guild_id") : null;
        // The link goes to the shell: only let numbers through.
        return ulong.TryParse(channelId, out var id) && (guild == null || ulong.TryParse(guild, out _))
            ? $"discord://-/channels/{guild ?? "@me"}/{id}" : "discord://-/";
    }

    async Task SetVoiceAsync(object args)
    {
        if (await TrySendAsync("SET_VOICE_SETTINGS", args) is { } voice) Update(s => WithVoice(s, voice));
    }

    /// <returns>Null when Discord refused or is gone; the displayed state then stays what Discord last said.</returns>
    async Task<JsonElement?> TrySendAsync(string cmd, object args)
    {
        if (_ipc is not { } ipc) return null;
        try { return await ipc.SendAsync(cmd, args); }
        catch (Exception e) when (e is DiscordRpcException or IOException or TimeoutException) { return null; }
    }

    void OnEvent(DiscordIpc ipc, string evt, JsonElement data)
    {
        if (ipc != _ipc || data.ValueKind != JsonValueKind.Object) return;
        switch (evt)
        {
            case "VOICE_SETTINGS_UPDATE":
                Update(s => WithVoice(s, data));
                break;
            case "VOICE_CHANNEL_SELECT" when Text(data, "channel_id") == null:
                Update(s => s.WithoutCall());
                break;
            case "VOICE_CHANNEL_SELECT" or "VOICE_STATE_CREATE" or "VOICE_STATE_UPDATE" or "VOICE_STATE_DELETE":
                _ = RefreshCallAsync(ipc);
                break;
            case "SPEAKING_START" or "SPEAKING_STOP":
                var id = Text(data, "user_id");
                Update(s => s with
                {
                    Members = s.Members.Select(m => m.Id == id ? m with { Speaking = evt == "SPEAKING_START" } : m).ToArray(),
                });
                break;
            case "NOTIFICATION_CREATE" when DiscordNotification.Parse(data) is { } notification:
                NotificationReceived?.Invoke(notification);
                break;
        }
    }

    internal static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    static CallState WithVoice(CallState state, JsonElement voice) => state with
    {
        Muted = Flag(voice, "mute") ?? state.Muted,
        Deafened = Flag(voice, "deaf") ?? state.Deafened,
    };

    static bool? Flag(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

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
