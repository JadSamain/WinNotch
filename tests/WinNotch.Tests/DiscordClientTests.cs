using System.Text.Json;

namespace WinNotch.Tests;

public sealed class DiscordClientTests : IDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly FakeDiscord _discord = new();
    string? _storedToken = "token";
    bool _mute, _deaf;
    object _channel = Channel("9", Member("1", "Ana"), Member("2", "Bob"));

    static object Channel(string id, params object[] members) => new { id, voice_states = members };
    static object Member(string id, string nick, string? avatar = "abc") =>
        new { nick, user = new { id, username = "user" + id, avatar } };

    public DiscordClientTests() => _discord.Reply = Answer;
    public void Dispose() { _stop.Cancel(); _discord.Dispose(); }

    object? Answer(string cmd, JsonElement request) => cmd switch
    {
        "GET_VOICE_SETTINGS" or "SET_VOICE_SETTINGS" => new { mute = _mute, deaf = _deaf },
        "GET_SELECTED_VOICE_CHANNEL" => _channel,
        _ => new { },
    };

    async Task<DiscordClient> Start(DiscordStatus expected = DiscordStatus.Ready)
    {
        var client = new DiscordClient("1", () => Task.FromResult(_storedToken), _ => Task.FromResult("fresh"),
            _discord.Prefix, TimeSpan.FromMilliseconds(30));
        _ = client.RunAsync(_stop.Token);
        await Until(() => client.State.Status == expected);
        return client;
    }

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    string LastArgs(string cmd) => _discord.Commands(cmd).Last().GetProperty("args").GetRawText();

    [Fact]
    public async Task Starts_with_the_state_discord_reports()
    {
        _mute = true;
        var client = await Start();
        Assert.True(client.State is { InCall: true, Muted: true, Deafened: false, Since: not null });
        Assert.Equal(new CallMember[]
        {
            new("1", "Ana", "https://cdn.discordapp.com/avatars/1/abc.png?size=64", false),
            new("2", "Bob", "https://cdn.discordapp.com/avatars/2/abc.png?size=64", false),
        }, client.State.Members);
    }

    [Fact]
    public async Task Member_without_avatar_gets_a_default_one()
    {
        _channel = Channel("9", Member("199737254929760256", "Ana", null));
        var client = await Start();
        Assert.Equal($"https://cdn.discordapp.com/embed/avatars/{(199737254929760256UL >> 22) % 6}.png",
            client.State.Members.Single().Avatar);
    }

    [Fact]
    public async Task Speaking_member_is_marked_until_they_stop()
    {
        var client = await Start();
        await _discord.EventAsync("SPEAKING_START", new { channel_id = "9", user_id = "2" });
        await Until(() => client.State.Members[1].Speaking);
        Assert.False(client.State.Members[0].Speaking);
        await _discord.EventAsync("SPEAKING_STOP", new { channel_id = "9", user_id = "2" });
        await Until(() => !client.State.Members[1].Speaking);
    }

    [Fact]
    public async Task Someone_joining_keeps_the_timer_and_who_speaks()
    {
        var client = await Start();
        var since = client.State.Since;
        await _discord.EventAsync("SPEAKING_START", new { channel_id = "9", user_id = "1" });
        _channel = Channel("9", Member("1", "Ana"), Member("2", "Bob"), Member("3", "Cleo"));
        await _discord.EventAsync("VOICE_STATE_CREATE", new { user = new { id = "3" } });
        await Until(() => client.State.Members.Count == 3);
        Assert.True(client.State.Members[0].Speaking);
        Assert.Equal(since, client.State.Since);
    }

    [Fact]
    public async Task Switching_channel_restarts_the_timer_and_follows_the_new_one()
    {
        var client = await Start();
        var since = client.State.Since;
        _channel = Channel("10", Member("4", "Dan"));
        await _discord.EventAsync("VOICE_CHANNEL_SELECT", new { channel_id = "10" });
        await Until(() => client.State.ChannelId == "10");
        Assert.NotEqual(since, client.State.Since);
        await Until(() => _discord.Commands("UNSUBSCRIBE").Any());
        Assert.Contains(_discord.Commands("SUBSCRIBE"), c => c.GetProperty("evt").GetString() == "SPEAKING_START"
            && c.GetProperty("args").GetRawText() == "{\"channel_id\":\"10\"}");
        Assert.All(_discord.Commands("UNSUBSCRIBE"), c => Assert.Equal("{\"channel_id\":\"9\"}", c.GetProperty("args").GetRawText()));
    }

    [Fact]
    public async Task Mute_sends_only_mute()
    {
        var client = await Start();
        _mute = true;
        await client.ToggleMuteAsync();
        Assert.Equal("{\"mute\":true}", LastArgs("SET_VOICE_SETTINGS"));
        Assert.True(client.State.Muted);
    }

    [Fact]
    public async Task Unmute_while_deafened_clears_both()
    {
        _mute = _deaf = true;
        var client = await Start();
        await client.ToggleMuteAsync();
        Assert.Equal("{\"mute\":false,\"deaf\":false}", LastArgs("SET_VOICE_SETTINGS"));
    }

    [Fact]
    public async Task Deafen_sends_only_deaf()
    {
        var client = await Start();
        await client.ToggleDeafenAsync();
        Assert.Equal("{\"deaf\":true}", LastArgs("SET_VOICE_SETTINGS"));
    }

    [Fact]
    public async Task Hang_up_sends_explicit_null()
    {
        var client = await Start();
        await client.HangUpAsync();
        Assert.Equal("{\"channel_id\":null}", LastArgs("SELECT_VOICE_CHANNEL"));
        Assert.False(client.State.InCall);
    }

    [Fact]
    public async Task State_follows_discord_not_the_click()
    {
        var client = await Start();
        _discord.Reply = (_, _) => new FakeDiscord.Error(1000, "locked");
        await client.ToggleMuteAsync();
        await client.HangUpAsync();
        Assert.False(client.State.Muted);
        Assert.True(client.State.InCall);

        await _discord.EventAsync("VOICE_SETTINGS_UPDATE", new { mute = true });
        await Until(() => client.State.Muted);
        await _discord.EventAsync("VOICE_SETTINGS_UPDATE", new { qos = true }); // no mute field: keep what is known
        await _discord.EventAsync("VOICE_CHANNEL_SELECT", new { channel_id = (string?)null });
        await Until(() => !client.State.InCall);
        Assert.True(client.State.Muted);
    }

    [Fact]
    public async Task Empty_reply_is_harmless()
    {
        var client = await Start();
        _discord.Reply = (_, _) => new FakeDiscord.JsonNull();
        await client.ToggleMuteAsync();
        Assert.False(client.State.Muted);
    }

    [Fact]
    public async Task Refused_unsubscribe_still_follows_the_new_channel()
    {
        await Start();
        _channel = Channel("10", Member("4", "Dan"));
        _discord.Reply = (cmd, r) => cmd == "UNSUBSCRIBE" ? new FakeDiscord.Error(4004, "event") : Answer(cmd, r);
        await _discord.EventAsync("VOICE_CHANNEL_SELECT", new { channel_id = "10" });
        await Until(() => _discord.Commands("SUBSCRIBE").Count(c => c.GetProperty("args").GetRawText().Contains("10")) == 5);
    }

    [Theory]
    [InlineData("77", "5", "discord://-/channels/77/5")]
    [InlineData(null, "5", "discord://-/channels/@me/5")] // private message
    [InlineData("77", "5/../x", "discord://-/")]
    public async Task Notification_link_targets_its_conversation(string? guild, string channel, string link)
    {
        _discord.Reply = (cmd, r) => cmd == "SELECT_TEXT_CHANNEL" ? new { guild_id = guild } : Answer(cmd, r);
        var client = await Start();
        Assert.Equal(link, await client.OpenChannelAsync(channel));
    }

    [Fact]
    public async Task Without_token_asks_for_consent_only_on_click()
    {
        _storedToken = null;
        var client = await Start(DiscordStatus.NeedsAuth);
        Assert.Empty(_discord.Commands("AUTHENTICATE"));
        await client.ConnectAccountAsync();
        Assert.Equal(DiscordStatus.Ready, client.State.Status);
        Assert.Equal("{\"access_token\":\"fresh\"}", LastArgs("AUTHENTICATE"));
    }

    [Fact]
    public async Task Revoked_token_asks_for_consent_again()
    {
        _discord.Reply = (cmd, r) => cmd == "AUTHENTICATE" ? new FakeDiscord.Error(4009, "Invalid token") : Answer(cmd, r);
        await Start(DiscordStatus.NeedsAuth);
    }

    [Fact]
    public async Task Notification_scope_refused_keeps_call_controls()
    {
        _discord.Reply = (cmd, r) => r.GetProperty("evt").GetString() == "NOTIFICATION_CREATE"
            ? new FakeDiscord.Error(4006, "scope") : Answer(cmd, r);
        await Start();
    }

    [Fact]
    public async Task Notifications_are_raised()
    {
        var client = await Start();
        var seen = new TaskCompletionSource<DiscordNotification>();
        client.NotificationReceived += seen.SetResult;
        await _discord.EventAsync("NOTIFICATION_CREATE", new { channel_id = "5", title = "Ana", body = "salut" });
        Assert.Equal(new("5", "Ana", "salut", null), await seen.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await client.OpenChannelAsync("5");
        Assert.Equal("{\"channel_id\":\"5\"}", LastArgs("SELECT_TEXT_CHANNEL"));
    }

    [Fact]
    public async Task Reconnects_after_discord_restarts()
    {
        var client = await Start();
        _discord.Dispose();
        await Until(() => client.State.Status == DiscordStatus.Offline);
        Assert.False(client.State.InCall);
        await client.ToggleMuteAsync(); // must not throw
        using var restarted = new FakeDiscord(_discord.Prefix) { Reply = Answer };
        await Until(() => client.State.Status == DiscordStatus.Ready);
    }

    static DiscordNotification? Parse(string json) =>
        DiscordNotification.Parse(JsonSerializer.Deserialize<JsonElement>(json));

    [Fact]
    public void Notification_is_parsed() => Assert.Equal(
        new DiscordNotification("1", "a", "b", "https://cdn.discordapp.com/x.png"),
        Parse("{\"channel_id\":\"1\",\"title\":\"a\",\"body\":\"b\",\"icon_url\":\"https://cdn.discordapp.com/x.png\"}"));

    [Theory]
    [InlineData("http://cdn.discordapp.com/x.png")]
    [InlineData("https://cdn.discordapp.com.evil.test/x.png")]
    [InlineData("file:///C:/x.png")]
    public void Notification_icon_from_another_host_is_dropped(string url) =>
        Assert.Null(Parse($"{{\"channel_id\":\"1\",\"title\":\"a\",\"body\":\"b\",\"icon_url\":\"{url}\"}}")!.IconUrl);

    [Fact]
    public void Notification_without_channel_is_ignored() => Assert.Null(Parse("{\"title\":\"a\"}"));
}
