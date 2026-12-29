using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria;

/// <summary>Sunucunun doğruladığı Discord profili.</summary>
public sealed record AccountInfo(string Id, string Name, bool Owner, string[] Caps)
{
    public string Display { get; init; } = "";
    public string Avatar { get; init; } = "";
    public string Role { get; init; } = "";
    public string Guild { get; init; } = "";
    public string Bot { get; init; } = "";
    public bool Member { get; init; }
    public int Members { get; init; }
    public int Online { get; init; }
    /// <summary>ok, not_member, no_access, blocked</summary>
    public string Stage { get; init; } = "ok";
}

public enum SessionState { Ok, Denied, ServerDown }

/// <summary>Masaüstü uygulamasının yerel sunucuyla konuşan tarafı.</summary>
public sealed class BackendClient
{
    readonly HttpClient _http;
    readonly string _dir;

    public BackendClient(int port, string serverDir)
    {
        _dir = serverDir;
        _http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(30) };
    }

    async Task<(int code, JsonElement body)> SendAsync(HttpMethod method, string path, string? header = null, string? value = null, object? body = null, bool refresh = false)
    {
        using var req = new HttpRequestMessage(method, path);
        if (header != null) req.Headers.Add(header, value);
        if (refresh) req.Headers.Add("X-Aria-Refresh", "1");
        // ByteArrayContent: Content-Length her zaman yazılır.
        if (body != null) req.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));
        try
        {
            using var res = await _http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            return ((int)res.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return (0, default); }
    }

    public static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    public static int Num(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    public static bool Flag(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    public static string[] Strings(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>();

    public async Task<bool> IsUpAsync() => (await SendAsync(HttpMethod.Get, "/health")).code == 200;
    public async Task<bool> IsConfiguredAsync() { var (code, b) = await SendAsync(HttpMethod.Get, "/health"); return code == 200 && Flag(b, "configured"); }

    public async Task<(string url, string poll, string error)> StartLoginAsync()
    {
        var (code, b) = await SendAsync(HttpMethod.Post, "/auth/start");
        return code == 200 ? (Str(b, "url"), Str(b, "poll"), "") : ("", "", code == 0 ? "ARIA sunucusu çalışmıyor." : Str(b, "error"));
    }

    /// <summary>Henüz bitmediyse ("", "").</summary>
    public async Task<(string token, string error)> PollAsync(string poll)
    {
        var (code, b) = await SendAsync(HttpMethod.Get, "/auth/poll", "X-Aria-Poll", poll);
        return code switch { 200 => (Str(b, "token"), ""), 202 => ("", ""), 0 => ("", "ARIA sunucusuna ulaşılamıyor."), _ => ("", Str(b, "error")) };
    }

    public async Task<(SessionState state, AccountInfo? account, string error)> CheckAsync(string token, bool refresh = false)
    {
        var (code, b) = await SendAsync(HttpMethod.Get, "/session", "X-Aria-Session", token, refresh: refresh);
        if (code == 401) return (SessionState.Denied, null, Str(b, "error"));
        if (code is not (200 or 403)) return (SessionState.ServerDown, null, code == 503 ? Str(b, "error") : "ARIA sunucusuna ulaşılamıyor.");
        var account = new AccountInfo(Str(b, "id"), Str(b, "name"), Flag(b, "owner"), Strings(b, "caps"))
        {
            Display = Str(b, "display"), Avatar = Str(b, "avatar"), Role = Str(b, "role"), Guild = Str(b, "guild"),
            Bot = Str(b, "bot"), Member = Flag(b, "member"), Stage = Str(b, "stage"), Members = Num(b, "members"), Online = Num(b, "online")
        };
        return (code == 200 ? SessionState.Ok : SessionState.Denied, account, Str(b, "error"));
    }

    public Task LogoutAsync(string token) => SendAsync(HttpMethod.Post, "/session/logout", "X-Aria-Session", token);

    /// <summary>Sunucu Yönetimi istekleri; yetkiyi sunucu denetler. Hata varsa error doludur.</summary>
    public async Task<(JsonElement body, string error)> ManageAsync(string token, string path, object? body = null, bool post = false)
    {
        var (code, b) = await SendAsync(post || body != null ? HttpMethod.Post : HttpMethod.Get, "/manage/" + path, "X-Aria-Session", token, body);
        return code == 200 ? (b, "") : (b, code == 0 ? "ARIA sunucusuna ulaşılamıyor." : Str(b, "error"));
    }

    public async Task<string> AdminAsync(string path, bool post = true)
    {
        string key;
        try { key = File.ReadAllText(Path.Combine(_dir, "control.key")); }
        catch (IOException) { return "Sunucu kapalı."; }
        var (code, b) = await SendAsync(post ? HttpMethod.Post : HttpMethod.Get, "/admin/" + path, "X-Aria-Control", key);
        return code == 200 ? Str(b, "text") : "Sunucu kapalı.";
    }
}
