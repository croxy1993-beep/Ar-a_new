using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aria.Server;

/// <summary>
/// ARIA sunucusu: Discord botu, giriş ve oturumlar. Yalnızca 127.0.0.1'i dinler;
/// internete ya da ev ağına açılan hiçbir kapısı yoktur.
/// </summary>
public sealed partial class ServerHost
{
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria", "server");

    readonly string _dir;
    readonly Func<Secrets> _secrets;
    readonly Database _db;
    readonly Access _access;
    readonly DiscordApi _api;
    readonly Gateway _gateway;
    readonly Commands _commands;
    readonly string _authorizeUrl;
    readonly DateTime _started = DateTime.UtcNow;
    readonly TaskCompletionSource _quit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TcpListener? _listener;
    string _controlKey = "";
    public int Port { get; private set; }
    public Task Stopped => _quit.Task;
    public Database Db => _db;
    public string DataDir => _dir;
    public Commands Commands => _commands;
    public Gateway Gateway => _gateway;
    public Community Community => _community;
    readonly Community _community;
    readonly Profiles _profiles;
    public Profiles Profiles => _profiles;
    readonly Games _games;
    public Games Games => _games;

    sealed class Login { public string Poll = "", Error = "", Token = ""; public DateTime Expires; public bool Used; }
    readonly ConcurrentDictionary<string, Login> _logins = new();
    readonly ConcurrentDictionary<string, (Member? member, DateTime at)> _members = new();

    public ServerHost(string dir, Func<Secrets> secrets, string apiBase = "https://discord.com/api/v10", string authorizeUrl = "https://discord.com/oauth2/authorize")
    {
        _dir = dir;
        _secrets = secrets;
        _authorizeUrl = authorizeUrl;
        _db = new Database(Path.Combine(dir, "aria-db.json"));
        _access = new Access(_db);
        _api = new DiscordApi(secrets, apiBase);
        _gateway = new Gateway(secrets, _api, Log);
        _commands = new Commands(_api, _db, _access) { Status = StatusText, Changed = Changed };
        _community = new Community(_api, _db, Log);
        _commands.Panel = _community.PostPanelAsync;
        _profiles = new Profiles(_api, _db);
        _games = new Games(_api, _db, _profiles, Log);
        _profiles.Play = _games.CommandAsync;
        _gateway.Dispatch = OnDiscordAsync;
    }

    public void Log(string text)
    {
        try
        {
            var file = Path.Combine(_dir, "server.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Move(file, file + ".old", true);
            File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
        }
        catch (IOException) { }
    }

    /// <summary>Port doluysa (sunucu zaten açıksa) SocketException fırlatır.</summary>
    public void Start(int port = AriaIds.Port)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _controlKey = Keys.New();
        File.WriteAllText(Path.Combine(_dir, "control.key"), _controlKey);
        _ = Task.Run(AcceptAsync);
        Log($"Sunucu başladı (127.0.0.1:{Port}).");
        StartBot();
    }

    public string StartBot()
    {
        if (!_secrets().Complete) return "Bot token ve Client Secret ayarlanmamış.";
        _gateway.Start();
        return "Bot başlatılıyor.";
    }

    public async Task StopAsync()
    {
        await _gateway.StopAsync();
        _listener?.Stop();
        Log("Sunucu durdu.");
        _quit.TrySetResult();
    }

    string StatusText()
    {
        var up = DateTime.UtcNow - _started;
        return $"Bot: {_gateway.State}" + (_gateway.Content ? "" : "\n⚠ .help ve profil komutları kapalı: Developer Portal > Bot > Message Content Intent açın, sonra botu durdurup başlatın.") + "\nARIA sunucusu: çalışıyor ({(int)up.TotalHours} sa {up.Minutes} dk)\n" +
               $"Bilgisayar: {Environment.MachineName}\nAçık oturum: {_db.Read(d => d.Sessions.Count(s => s.Expires > DateTime.UtcNow))}";
    }

    void Changed(string userId, bool endSessions)
    {
        _guild = default;
        if (userId.Length == 0) { _members.Clear(); return; }
        _members.TryRemove(userId, out _);
        if (endSessions) Log("Erişim değişti: " + userId);
    }

    async Task OnDiscordAsync(string type, JsonElement d)
    {
        switch (type)
        {
            case "READY":
                await _commands.RegisterAsync();
                Log("/arya komutları kaydedildi.");
                break;
            case "INTERACTION_CREATE":
                if (d.GetProperty("type").GetInt32() == 2) await _commands.HandleAsync(d);
                else if ((d.GetProperty("data").GetProperty("custom_id").GetString() ?? "").StartsWith("g:")) await _games.InteractionAsync(d);
                else if (Profiles.Handles(d.GetProperty("data").GetProperty("custom_id").GetString() ?? "")) await _profiles.InteractionAsync(d);
                else await _community.InteractionAsync(d);
                break;
            case "MESSAGE_CREATE":
                await _games.AnswerAsync(d);
                if (!await _profiles.MessageAsync(d)) await _community.MessageAsync(d);
                break;
            case "GUILD_CREATE":
                _profiles.GuildReady(d);
                break;
            case "VOICE_STATE_UPDATE":
                _profiles.Voice(d);
                break;
            case "CHANNEL_DELETE":
                _community.Close(d.GetProperty("id").GetString()!);
                break;
            case "GUILD_MEMBER_ADD":
            case "GUILD_MEMBER_UPDATE":
            case "GUILD_MEMBER_REMOVE":
                if (d.GetProperty("guild_id").GetString() != AriaIds.GuildId) break;
                var id = d.GetProperty("user").GetProperty("id").GetString()!;
                Changed(id, type == "GUILD_MEMBER_REMOVE");
                if (type != "GUILD_MEMBER_UPDATE") _db.Log(id, type == "GUILD_MEMBER_ADD" ? "katıldı" : "ayrıldı", id);
                break;
        }
    }

    /// <summary>Üyelik 30 saniye önbellekte tutulur. Discord'a ulaşılamazsa en fazla 10 dakikalık bilgi kullanılır.</summary>
    async Task<Member?> MembershipAsync(string userId)
    {
        var have = _members.TryGetValue(userId, out var c);
        if (have && DateTime.UtcNow - c.at < TimeSpan.FromSeconds(30)) return c.member;
        try
        {
            var m = await _api.MemberAsync(userId);
            _members[userId] = (m, DateTime.UtcNow);
            return m;
        }
        catch (Exception ex)
        {
            Log("Üyelik sorgulanamadı: " + ex.Message);
            return have && DateTime.UtcNow - c.at < TimeSpan.FromMinutes(10) ? c.member : null;
        }
    }

    // ---- HTTP ----
    async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    sealed record Request(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers)
    {
        public string Body { get; init; } = "";
    }

    async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var limit = new CancellationTokenSource(8000);
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n"))
                {
                    if (head.Length > 8192 || await stream.ReadAsync(one, limit.Token) == 0) return;
                    head.Append((char)one[0]);
                }
                var lines = head.ToString().Split("\r\n");
                var first = lines[0].Split(' ');
                if (first.Length < 2) return;
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in lines.Skip(1)) { var at = l.IndexOf(':'); if (at > 0) headers[l[..at]] = l[(at + 1)..].Trim(); }
                var parts = first[1].Split('?', 2);
                var query = new Dictionary<string, string>();
                if (parts.Length == 2)
                    foreach (var kv in parts[1].Split('&')) { var p = kv.Split('=', 2); if (p.Length == 2) query[p[0]] = Uri.UnescapeDataString(p[1]); }

                // Başka bir alan adı bu porta yönlendirilemesin (DNS rebinding).
                var host = headers.GetValueOrDefault("Host") ?? "";
                if (host != $"127.0.0.1:{Port}" && host != $"localhost:{Port}") { await ReplyAsync(stream, 403, new { error = "host" }); return; }

                var payload = "";
                if (int.TryParse(headers.GetValueOrDefault("Content-Length"), out var length) && length > 0)
                {
                    if (length > 16384) { await ReplyAsync(stream, 413, new { error = "istek çok büyük" }); return; }
                    var buffer = new byte[length];
                    await stream.ReadExactlyAsync(buffer, limit.Token);
                    payload = Encoding.UTF8.GetString(buffer);
                }
                var (code, body) = await RouteAsync(new Request(first[0], parts[0], query, headers) { Body = payload });
                await ReplyAsync(stream, code, body);
                if (parts[0] == "/admin/shutdown" && code == 200) await StopAsync();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
            catch (Exception ex) { Log("İstek hatası: " + ex.Message); }
        }
    }

    static async Task ReplyAsync(Stream s, int code, object body)
    {
        bool html = body is string;
        var bytes = Encoding.UTF8.GetBytes(html ? (string)body : JsonSerializer.Serialize(body));
        var head = $"HTTP/1.1 {code} X\r\nContent-Type: {(html ? "text/html" : "application/json")}; charset=utf-8\r\n" +
                   $"Content-Length: {bytes.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head));
        await s.WriteAsync(bytes);
    }

    static string Page(string text) => $"<!doctype html><meta charset=utf-8><title>ARIA</title><body style=\"background:#0b0614;color:#e9d5ff;font:18px system-ui;text-align:center;padding-top:20vh\">{WebUtility.HtmlEncode(text)}";

    async Task<(int, object)> RouteAsync(Request r)
    {
        var bearer = r.Headers.GetValueOrDefault("X-Aria-Session") ?? "";
        switch (r.Method + " " + r.Path)
        {
            case "GET /health":
                return (200, new { ok = true, configured = _secrets().Complete, bot = _gateway.State });

            case "POST /auth/start":
            {
                if (!_secrets().Complete) return (503, new { error = "Sunucuda bot token ve Client Secret ayarlanmamış." });
                foreach (var old in _logins.Where(x => x.Value.Expires < DateTime.UtcNow).ToList()) _logins.TryRemove(old.Key, out _);
                if (_logins.Count >= 20) return (429, new { error = "Çok fazla giriş denemesi, birkaç dakika bekle." });
                var state = Keys.New();
                var poll = Keys.New();
                _logins[state] = new Login { Poll = poll, Expires = DateTime.UtcNow.AddMinutes(5) };
                var url = $"{_authorizeUrl}?response_type=code&client_id={AriaIds.ClientId}&scope=identify&state={state}&redirect_uri={Uri.EscapeDataString(AriaIds.RedirectUri(Port))}";
                return (200, new { url, poll });
            }

            case "GET /auth/callback":
            {
                if (!_logins.TryGetValue(r.Query.GetValueOrDefault("state") ?? "", out var login) || login.Expires < DateTime.UtcNow)
                    return (400, Page("Bu giriş bağlantısının süresi dolmuş. ARIA'dan yeniden başlat."));
                lock (login) { if (login.Used) return (400, Page("Bu bağlantı zaten kullanıldı.")); login.Used = true; }
                if (!r.Query.TryGetValue("code", out var code)) { login.Error = "Discord girişi iptal edildi."; return (200, Page(login.Error)); }
                try
                {
                    var (id, name) = await _api.IdentifyAsync(code, AriaIds.RedirectUri(Port));
                    var m = await _api.MemberAsync(id); // hata olursa "üye değil" sanılmasın
                    _members[id] = (m, DateTime.UtcNow);
                    // Oturum yalnızca kimliği kanıtlar; neye izin olduğu her istekte yeniden hesaplanır.
                    var token = Keys.New();
                    _db.Write(d =>
                    {
                        foreach (var extra in d.Sessions.Where(s => s.UserId == id).OrderByDescending(s => s.Expires).Skip(4).ToList()) d.Sessions.Remove(extra);
                        d.Sessions.Add(new Session(Keys.Hash(token), id, name, DateTime.UtcNow.AddDays(7)));
                    });
                    _db.Log(id, m != null && _access.Evaluate(id, m.Roles, true).Allowed ? "giriş" : "giriş-erişimsiz", id, name);
                    login.Token = token;
                    return (200, Page("Discord hesabın doğrulandı. Bu sekmeyi kapatıp ARIA'ya dönebilirsin."));
                }
                catch (Exception ex)
                {
                    Log("Giriş hatası: " + ex.Message);
                    login.Error = "Discord girişi tamamlanamadı. Client Secret ve Redirect URI ayarını kontrol et.";
                    return (200, Page(login.Error));
                }
            }

            case "GET /auth/poll":
            {
                var poll = r.Headers.GetValueOrDefault("X-Aria-Poll") ?? "";
                var hit = _logins.FirstOrDefault(x => Keys.Same(x.Value.Poll, poll));
                if (hit.Value is null || hit.Value.Expires < DateTime.UtcNow) return (410, new { error = "Giriş süresi doldu." });
                if (hit.Value.Error.Length > 0) { _logins.TryRemove(hit.Key, out _); return (403, new { error = hit.Value.Error }); }
                if (hit.Value.Token.Length == 0) return (202, new { });
                _logins.TryRemove(hit.Key, out _); // belirteç yalnızca bir kez verilir
                return (200, new { token = hit.Value.Token });
            }

            case "GET /session":
                return await SessionAsync(bearer, r.Headers.ContainsKey("X-Aria-Refresh"));

            case "POST /session/logout":
            {
                var hash = Keys.Hash(bearer);
                _db.Write(d => d.Sessions.RemoveAll(s => s.Hash == hash));
                return (200, new { ok = true });
            }
        }

        if (r.Path.StartsWith("/manage/")) return await ManageAsync(bearer, r.Method + " " + r.Path, r.Query, r.Body);

        if (r.Path.StartsWith("/admin/"))
        {
            if (!Keys.Same(r.Headers.GetValueOrDefault("X-Aria-Control") ?? "", _controlKey)) return (401, new { error = "yetkisiz" });
            switch (r.Method + " " + r.Path)
            {
                case "GET /admin/status": return (200, new { text = StatusText(), configured = _secrets().Complete });
                case "POST /admin/bot/start": return (200, new { text = StartBot() });
                case "POST /admin/bot/stop": await _gateway.StopAsync(); return (200, new { text = "Bot durduruldu." });
                case "POST /admin/shutdown": return (200, new { text = "Sunucu kapanıyor." });
            }
        }
        return (404, new { error = "yok" });
    }
}
