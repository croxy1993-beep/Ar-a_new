using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria;

public sealed record AccountInfo(string Id, string Name, bool Owner, string[] Caps);
public enum SessionState { Ok, Denied, ServerDown }

/// <summary>Masaüstü uygulaması ve kontrol panelinin yerel sunucuyla konuşan tarafı.</summary>
public sealed class BackendClient
{
    readonly HttpClient _http;
    readonly string _dir;

    public BackendClient(int port, string serverDir)
    {
        _dir = serverDir;
        _http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(25) };
    }

    async Task<(int code, JsonElement body)> SendAsync(HttpMethod method, string path, string? header = null, string? value = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (header != null) req.Headers.Add(header, value);
        try
        {
            using var res = await _http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            return ((int)res.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return (0, default); }
    }

    static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public async Task<bool> IsUpAsync() => (await SendAsync(HttpMethod.Get, "/health")).code == 200;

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

    public async Task<(SessionState state, AccountInfo? account, string error)> CheckAsync(string token)
    {
        var (code, b) = await SendAsync(HttpMethod.Get, "/session", "X-Aria-Session", token);
        if (code == 200)
            return (SessionState.Ok, new AccountInfo(Str(b, "id"), Str(b, "name"), b.GetProperty("owner").GetBoolean(),
                b.GetProperty("caps").EnumerateArray().Select(c => c.GetString()!).ToArray()), "");
        return code is 401 or 403 ? (SessionState.Denied, null, Str(b, "error")) : (SessionState.ServerDown, null, "ARIA sunucusuna ulaşılamıyor.");
    }

    public Task LogoutAsync(string token) => SendAsync(HttpMethod.Post, "/session/logout", "X-Aria-Session", token);

    public async Task<string> AdminAsync(string path, bool post = true)
    {
        string key;
        try { key = File.ReadAllText(Path.Combine(_dir, "control.key")); }
        catch (IOException) { return "Sunucu kapalı."; }
        var (code, b) = await SendAsync(post ? HttpMethod.Post : HttpMethod.Get, "/admin/" + path, "X-Aria-Control", key);
        return code == 200 ? Str(b, "text") : "Sunucu kapalı.";
    }
}
