using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinNotch;

public record DiscordTokens(string Access, string Refresh, DateTimeOffset Expires);

/// <summary>OAuth2 with PKCE, so no client secret exists anywhere. Tokens are encrypted for the Windows user.</summary>
public class DiscordAuth
{
    static readonly string[] Scopes = { "rpc", "rpc.voice.read", "rpc.voice.write", "rpc.notifications.read" };

    readonly string _clientId, _file;
    readonly HttpClient _http;

    public DiscordAuth(string clientId, string tokenPath, HttpClient http) =>
        (_clientId, _file, _http) = (clientId, tokenPath, http);

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <returns>A usable access token, or null when the user has to give consent (again).</returns>
    public async Task<string?> GetStoredTokenAsync()
    {
        if (Load() is not { } tokens) return null;
        if (tokens.Expires > DateTimeOffset.UtcNow.AddHours(1)) return tokens.Access;
        return await RequestAsync(new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = tokens.Refresh,
            ["client_id"] = _clientId,
        });
    }

    /// <summary>Discord shows its consent window; this waits for the user's answer.</summary>
    public async Task<string> AuthorizeAsync(DiscordIpc ipc)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var reply = await ipc.SendAsync("AUTHORIZE", new
        {
            client_id = _clientId,
            scopes = Scopes,
            code_challenge = Challenge(verifier),
            code_challenge_method = "S256",
        }, timeout: TimeSpan.FromMinutes(2));
        return await RequestAsync(new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = reply.GetProperty("code").GetString()!,
            ["redirect_uri"] = "http://localhost",
            ["client_id"] = _clientId,
            ["code_verifier"] = verifier,
        }) ?? throw new HttpRequestException("Discord refused the authorization code.");
    }

    async Task<string?> RequestAsync(Dictionary<string, string> form)
    {
        using var response = await _http.PostAsync("https://discord.com/api/oauth2/token", new FormUrlEncodedContent(form));
        if ((int)response.StatusCode is 400 or 401) return null;
        response.EnsureSuccessStatusCode();
        var json = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        var tokens = new DiscordTokens(json.GetProperty("access_token").GetString()!, json.GetProperty("refresh_token").GetString()!,
            DateTimeOffset.UtcNow.AddSeconds(json.GetProperty("expires_in").GetInt32()));
        Save(tokens);
        return tokens.Access;
    }

    public void Save(DiscordTokens tokens)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllBytes(_file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(tokens), null, DataProtectionScope.CurrentUser));
    }

    DiscordTokens? Load()
    {
        if (!File.Exists(_file)) return null;
        try
        {
            return JsonSerializer.Deserialize<DiscordTokens>(
                ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }
}
