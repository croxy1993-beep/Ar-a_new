using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aria.Server;

public sealed class DiscordException : Exception
{
    public readonly int Status;
    public DiscordException(int status, string message) : base(message) => Status = status;
}

public sealed record Member(string Id, string Name, string[] Roles, string? TimeoutUntil)
{
    public string Display { get; init; } = "";
    public string Avatar { get; init; } = "";
    public bool Bot { get; init; }
}

public sealed record Role(string Id, string Name, int Position, int Color, bool Managed);
public sealed record Guild(string Id, string Name, string OwnerId, Role[] Roles)
{
    public int Members { get; init; }
    public int Online { get; init; }
}

public sealed class DiscordApi
{
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    readonly Func<Secrets> _secrets;
    public readonly string Base;

    public DiscordApi(Func<Secrets> secrets, string baseUrl = "https://discord.com/api/v10")
    {
        _secrets = secrets;
        Base = baseUrl;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DiscordBot (https://github.com/croxy1993-beep/Ar-a, 1.2)");
    }

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body = null, string? reason = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, Base + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bot", _secrets().BotToken);
            if (reason != null) req.Headers.Add("X-Audit-Log-Reason", Uri.EscapeDataString(reason));
            if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var res = await _http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt < 3)
            {
                double wait = 1;
                try { wait = JsonDocument.Parse(text).RootElement.GetProperty("retry_after").GetDouble(); } catch { }
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 0.1, 30)));
                continue;
            }
            if (!res.IsSuccessStatusCode) throw new DiscordException((int)res.StatusCode, text);
            return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        }
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public static string AvatarUrl(string userId, string hash)
    {
        if (hash.Length > 0) return $"https://cdn.discordapp.com/avatars/{userId}/{hash}.png?size=128";
        ulong.TryParse(userId, out var id);
        return $"https://cdn.discordapp.com/embed/avatars/{(id >> 22) % 6}.png";
    }

    public static Member ParseMember(JsonElement m)
    {
        var u = m.GetProperty("user");
        var id = u.GetProperty("id").GetString()!;
        var name = u.GetProperty("username").GetString()!;
        var display = Str(m, "nick");
        if (display.Length == 0) display = Str(u, "global_name");
        return new Member(id, name, m.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray(),
            Str(m, "communication_disabled_until") is { Length: > 0 } t ? t : null)
        {
            Display = display.Length == 0 ? name : display,
            Avatar = AvatarUrl(id, Str(u, "avatar")),
            Bot = u.TryGetProperty("bot", out var b) && b.ValueKind == JsonValueKind.True
        };
    }

    public async Task<Guild> GuildAsync()
    {
        var g = await SendAsync(HttpMethod.Get, $"/guilds/{AriaIds.GuildId}?with_counts=true");
        return new Guild(AriaIds.GuildId, Str(g, "name"), Str(g, "owner_id"), g.GetProperty("roles").EnumerateArray()
            .Select(r => new Role(r.GetProperty("id").GetString()!, Str(r, "name"), r.GetProperty("position").GetInt32(),
                r.TryGetProperty("color", out var c) ? c.GetInt32() : 0, r.TryGetProperty("managed", out var mg) && mg.GetBoolean()))
            .ToArray())
        {
            Members = g.TryGetProperty("approximate_member_count", out var mc) ? mc.GetInt32() : 0,
            Online = g.TryGetProperty("approximate_presence_count", out var pc) ? pc.GetInt32() : 0
        };
    }

    public async Task<List<Member>> MembersAsync()
        => (await SendAsync(HttpMethod.Get, $"/guilds/{AriaIds.GuildId}/members?limit=1000")).EnumerateArray().Select(ParseMember).ToList();

    /// <summary>Üye değilse null. Discord'a ulaşılamazsa hata fırlatır.</summary>
    public async Task<Member?> MemberAsync(string userId)
    {
        try { return ParseMember(await SendAsync(HttpMethod.Get, $"/guilds/{AriaIds.GuildId}/members/{userId}")); }
        catch (DiscordException ex) when (ex.Status == 404) { return null; }
    }

    /// <summary>OAuth2 kodunu kullanıcı kimliğine çevirir. Discord belirteci saklanmaz.</summary>
    public async Task<(string id, string name)> IdentifyAsync(string code, string redirectUri)
    {
        using var res = await _http.PostAsync(Base + "/oauth2/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = AriaIds.ClientId, ["client_secret"] = _secrets().ClientSecret,
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri
        }));
        if (!res.IsSuccessStatusCode) throw new DiscordException((int)res.StatusCode, "Discord giriş kodunu kabul etmedi.");
        var access = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("access_token").GetString();
        using var req = new HttpRequestMessage(HttpMethod.Get, Base + "/users/@me");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var me = await _http.SendAsync(req);
        if (!me.IsSuccessStatusCode) throw new DiscordException((int)me.StatusCode, "Discord kimliği alınamadı.");
        var r = JsonDocument.Parse(await me.Content.ReadAsStringAsync()).RootElement;
        return (r.GetProperty("id").GetString()!, r.GetProperty("username").GetString()!);
    }
}

/// <summary>Discord Gateway bağlantısı: kalp atışı, kaldığı yerden devam ve yeniden bağlanma.</summary>
public sealed class Gateway
{
    // GUILDS, GUILD_MEMBERS (portalda açılmalı), GUILD_MODERATION, GUILD_VOICE_STATES, GUILD_MESSAGES
    const int Intents = 1 | 2 | 4 | 128 | 512;
    const int ContentIntent = 1 << 15; // Message Content: noktalı komutlar için (portalda açılmalı)
    /// <summary>Portalda Message Content kapalıysa false olur; bot yine bağlanır, noktalı komutlar çalışmaz.</summary>
    public bool Content { get; private set; } = true;
    readonly Func<Secrets> _secrets;
    readonly DiscordApi _api;
    readonly Action<string> _log;
    public Func<string, JsonElement, Task>? Dispatch;
    public string State { get; private set; } = "kapalı";
    public TimeSpan RetryBase = TimeSpan.FromSeconds(2);
    CancellationTokenSource? _cts;
    Task? _run;

    public Gateway(Func<Secrets> secrets, DiscordApi api, Action<string> log) { _secrets = secrets; _api = api; _log = log; }
    public bool Running => _run is { IsCompleted: false };

    public void Start()
    {
        if (Running) return;
        _cts = new CancellationTokenSource();
        Content = true; // ayar açılmış olabilir, yeniden dene
        _run = Task.Run(() => RunAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_run != null) await _run;
        State = "kapalı";
    }

    async Task RunAsync(CancellationToken stop)
    {
        string? session = null, resumeUrl = null;
        long? seq = null;
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            using var ws = new ClientWebSocket();
            using var life = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var send = new SemaphoreSlim(1, 1);
            async Task Send(object o)
            {
                await send.WaitAsync(life.Token);
                try { await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text, true, life.Token); }
                finally { send.Release(); }
            }
            Task beat = Task.CompletedTask;
            try
            {
                State = "bağlanıyor";
                var url = resumeUrl ?? (await _api.SendAsync(HttpMethod.Get, "/gateway/bot")).GetProperty("url").GetString()!;
                await ws.ConnectAsync(new Uri(url.TrimEnd('/') + "/?v=10&encoding=json"), life.Token);
                bool acked = true;
                while (true)
                {
                    var msg = await ReceiveAsync(ws, life.Token);
                    if (msg is null) break;
                    var root = msg.Value;
                    int op = root.GetProperty("op").GetInt32();
                    if (root.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.Number) seq = s.GetInt64();
                    if (op == 10)
                    {
                        var every = root.GetProperty("d").GetProperty("heartbeat_interval").GetInt32();
                        beat = Task.Run(async () =>
                        {
                            await Task.Delay(Random.Shared.Next(every), life.Token);
                            while (true)
                            {
                                // Önceki atışa cevap gelmediyse bağlantı ölmüştür.
                                if (!acked) { ws.Abort(); return; }
                                acked = false;
                                await Send(new { op = 1, d = seq });
                                await Task.Delay(every, life.Token);
                            }
                        });
                        if (session != null) await Send(new { op = 6, d = new { token = _secrets().BotToken, session_id = session, seq } });
                        else await Send(new
                        {
                            op = 2,
                            d = new
                            {
                                token = _secrets().BotToken, intents = Content ? Intents | ContentIntent : Intents,
                                properties = new { os = "windows", browser = "aria", device = "aria" },
                                presence = new { status = "online", since = (long?)null, afk = false, activities = new[] { new { name = "ARIA sunucusu", type = 3 } } }
                            }
                        });
                    }
                    else if (op == 11) acked = true;
                    else if (op == 1) await Send(new { op = 1, d = seq });
                    else if (op == 7) break;
                    else if (op == 9) { if (!root.GetProperty("d").GetBoolean()) { session = null; resumeUrl = null; seq = null; } await Task.Delay(RetryBase, stop); break; }
                    else if (op == 0)
                    {
                        var type = root.GetProperty("t").GetString()!;
                        var d = root.GetProperty("d").Clone();
                        if (type == "READY")
                        {
                            session = d.GetProperty("session_id").GetString();
                            resumeUrl = d.GetProperty("resume_gateway_url").GetString();
                        }
                        if (type is "READY" or "RESUMED") { State = "çevrimiçi"; failures = 0; _log("Bot çevrimiçi (" + type + ")."); }
                        if (Dispatch != null)
                            _ = Task.Run(async () => { try { await Dispatch(type, d); } catch (Exception ex) { _log($"{type} işlenemedi: {ex.Message}"); } });
                    }
                }
                // Kimlik/izin hataları tekrar denemekle düzelmez.
                var code = (int?)ws.CloseStatus;
                if (code == 4014 && Content)
                {
                    Content = false;
                    session = null; resumeUrl = null; seq = null;
                    _log("Developer Portal'da Message Content Intent kapalı: noktalı komutlar (.help) devre dışı.");
                    continue;
                }
                if (code is 4004 or 4010 or 4011 or 4012 or 4013 or 4014)
                {
                    State = code == 4004 ? "hata: bot token geçersiz" : code == 4014 ? "hata: Developer Portal'da Server Members Intent kapalı" : "hata: Discord " + code;
                    _log(State);
                    return;
                }
                if (code is 4007 or 4009) { session = null; resumeUrl = null; seq = null; }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (DiscordException ex) when (ex.Status == 401) { State = "hata: bot token geçersiz"; _log(State); return; }
            catch (Exception ex) { _log("Bağlantı hatası: " + ex.Message); }
            finally
            {
                life.Cancel();
                try { await beat; } catch { }
            }
            if (stop.IsCancellationRequested) return;
            State = "yeniden bağlanacak";
            var wait = TimeSpan.FromTicks(RetryBase.Ticks * (1L << Math.Min(failures++, 5)));
            try { await Task.Delay(wait, stop); } catch (OperationCanceledException) { return; }
        }
    }

    static async Task<JsonElement?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        while (true)
        {
            var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (ms.Length > 8_000_000) throw new InvalidDataException("mesaj çok büyük");
            if (r.EndOfMessage) return JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
        }
    }
}
