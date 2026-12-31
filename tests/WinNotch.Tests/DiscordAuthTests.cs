using System.IO;
using System.Net;
using System.Net.Http;

namespace WinNotch.Tests;

public sealed class DiscordAuthTests : IDisposable
{
    readonly string _file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "discord.bin");
    readonly FakeHttp _http = new();
    DiscordAuth Auth => new("42", _file, new HttpClient(_http));

    public void Dispose() { if (File.Exists(_file)) Directory.Delete(Path.GetDirectoryName(_file)!, true); }

    [Fact]
    public void Challenge_matches_rfc7636() => Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
        DiscordAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public async Task No_file_means_no_token() => Assert.Null(await Auth.GetStoredTokenAsync());

    [Fact]
    public async Task Valid_token_is_reused_and_encrypted_on_disk()
    {
        Auth.Save(new("access-1", "refresh-1", DateTimeOffset.UtcNow.AddDays(6)));
        Assert.Equal("access-1", await Auth.GetStoredTokenAsync());
        Assert.Null(_http.LastBody);
        Assert.DoesNotContain("access-1", File.ReadAllText(_file));
    }

    [Fact]
    public async Task Expired_token_is_refreshed_without_secret()
    {
        Auth.Save(new("old", "refresh-1", DateTimeOffset.UtcNow.AddHours(-1)));
        _http.Body = "{\"access_token\":\"new\",\"refresh_token\":\"refresh-2\",\"expires_in\":604800}";
        Assert.Equal("new", await Auth.GetStoredTokenAsync());
        Assert.Equal("grant_type=refresh_token&refresh_token=refresh-1&client_id=42", _http.LastBody);
        Assert.Equal("new", await Auth.GetStoredTokenAsync()); // the new pair was stored
    }

    [Fact]
    public async Task Rejected_refresh_returns_null()
    {
        Auth.Save(new("old", "refresh-1", DateTimeOffset.UtcNow.AddHours(-1)));
        _http.Status = HttpStatusCode.BadRequest;
        Assert.Null(await Auth.GetStoredTokenAsync());
    }

    [Fact]
    public async Task Unreadable_file_returns_null()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, "garbage");
        Assert.Null(await Auth.GetStoredTokenAsync());
    }

    sealed class FakeHttp : HttpMessageHandler
    {
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "{}";
        public string? LastBody;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastBody = await request.Content!.ReadAsStringAsync(ct);
            return new(Status) { Content = new StringContent(Body) };
        }
    }
}
