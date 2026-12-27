using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aria;
using Aria.Server;

/// <summary>Gerçek Discord yerine geçen yerel taklit: REST + Gateway.</summary>
sealed class FakeDiscord
{
    public const string Owner1 = "1020761559141711882", Owner2 = "996042982291673130", Guest = "555000111222333444", Stranger = "999000111222333444";
    public readonly string Url, Ws;
    public readonly ConcurrentQueue<(string method, string path, string body)> Calls = new();
    public readonly ConcurrentQueue<(int op, JsonElement d)> Received = new();
    public readonly Dictionary<string, List<string>> Members = new() { [Owner1] = new(), [Owner2] = new(), [Guest] = new() { "777" } };
    public string CodeUser = Owner1;
    public bool Down, RateLimitOnce;
    public WebSocket? Socket;
    public int Connections, CloseWith;
    readonly HttpListener _l = new();

    public FakeDiscord(int port)
    {
        Url = $"http://localhost:{port}/api"; Ws = $"ws://localhost:{port}/gw";
        _l.Prefixes.Add($"http://localhost:{port}/"); _l.Start();
        _ = Task.Run(async () => { while (_l.IsListening) { var c = await _l.GetContextAsync(); _ = Task.Run(() => Handle(c)); } });
    }

    public Task Push(string type, object d) => Socket!.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { op = 0, t = type, s = 1, d }), WebSocketMessageType.Text, true, default);

    async Task Handle(HttpListenerContext c)
    {
        if (c.Request.IsWebSocketRequest) { await Gateway(c); return; }
        var path = c.Request.Url!.AbsolutePath["/api".Length..];
        var body = new StreamReader(c.Request.InputStream).ReadToEnd();
        Calls.Enqueue((c.Request.HttpMethod, path, body));
        int code = 200; object result = new { };
        var parts = path.Trim('/').Split('/');
        if (Down) code = 500;
        else if (RateLimitOnce) { RateLimitOnce = false; code = 429; result = new { retry_after = 0.2 }; }
        else if (path == "/gateway/bot") result = new { url = Ws };
        else if (path == "/oauth2/token") result = new { access_token = "gecici" };
        else if (path == "/users/@me") result = new { id = CodeUser, username = "kullanici" };
        else if (parts is ["guilds", _, "members", var uid] && c.Request.HttpMethod == "GET")
        {
            if (Members.TryGetValue(uid, out var roles)) result = new { user = new { id = uid, username = "u" + uid[..3] }, roles };
            else code = 404;
        }
        else if (path.EndsWith("/bans?limit=50") || (parts.Length == 3 && parts[2] == "bans")) result = new object[0];
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result);
        c.Response.StatusCode = code; c.Response.ContentType = "application/json";
        await c.Response.OutputStream.WriteAsync(bytes); c.Response.Close();
    }

    async Task Gateway(HttpListenerContext c)
    {
        var ws = (await c.AcceptWebSocketAsync(null)).WebSocket;
        Socket = ws; Interlocked.Increment(ref Connections);
        async Task Send(object o) => await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text, true, default);
        if (CloseWith != 0) { await ws.CloseOutputAsync((WebSocketCloseStatus)CloseWith, "x", default); return; }
        await Send(new { op = 10, d = new { heartbeat_interval = 200 } });
        var buf = new byte[65536];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), default);
                if (r.MessageType == WebSocketMessageType.Close) break;
                var m = JsonDocument.Parse(buf.AsMemory(0, r.Count)).RootElement.Clone();
                int op = m.GetProperty("op").GetInt32();
                Received.Enqueue((op, m.GetProperty("d").Clone()));
                if (op == 1) await Send(new { op = 11 });
                if (op == 2) await Send(new { op = 0, t = "READY", s = 1, d = new { session_id = "oturum1", resume_gateway_url = Ws } });
                if (op == 6) await Send(new { op = 0, t = "RESUMED", s = 2, d = new { } });
            }
        }
        catch (WebSocketException) { }
    }
}

static class ServerTests
{
    static async Task<bool> Until(Func<bool> f, int ms = 6000)
    {
        for (var t = 0; t < ms; t += 50) { if (f()) return true; await Task.Delay(50); }
        return f();
    }

    public static async Task Run(Action<string, bool> check)
    {
        var fake = new FakeDiscord(18999);
        var dir = Directory.CreateTempSubdirectory("aria-srv-").FullName;
        var secrets = new Secrets { BotToken = "test-bot", ClientSecret = "test-secret" };
        var host = new ServerHost(dir, () => secrets, fake.Url, "http://discord.test/authorize");
        host.Gateway.RetryBase = TimeSpan.FromMilliseconds(100);
        host.Start(0);
        var client = new BackendClient(host.Port, dir);

        // Gateway
        check("bot çevrimiçi oluyor", await Until(() => host.Gateway.State == "çevrimiçi"));
        check("kimlik doğru niyetlerle gönderildi", fake.Received.Any(x => x.op == 2 && x.d.GetProperty("intents").GetInt32() == 7));
        check("/arya komutları sunucuya kaydedildi", await Until(() => fake.Calls.Any(x => x.method == "PUT" && x.path == $"/applications/{AriaIds.ClientId}/guilds/{AriaIds.GuildId}/commands")));
        check("kalp atışı gönderiliyor", await Until(() => fake.Received.Count(x => x.op == 1) >= 3));
        fake.Socket!.Abort();
        check("kopunca kaldığı yerden bağlanıyor", await Until(() => fake.Received.Any(x => x.op == 6) && host.Gateway.State == "çevrimiçi"));

        // Giriş
        async Task<(string token, string error)> Login(string user, bool forge = false)
        {
            fake.CodeUser = user;
            var (url, poll, err) = await client.StartLoginAsync();
            if (err.Length > 0) return ("", err);
            var state = System.Text.RegularExpressions.Regex.Match(url, "state=([0-9A-F]+)").Groups[1].Value;
            using var h = new HttpClient();
            await h.GetAsync($"http://127.0.0.1:{host.Port}/auth/callback?code=abc&state={(forge ? "AAAA" : state)}");
            return await client.PollAsync(poll);
        }
        var (owner, _) = await Login(FakeDiscord.Owner1);
        check("yönetici girebiliyor", owner.Length == 64);
        var me = await client.CheckAsync(owner);
        check("yönetici bütün özelliklere sahip", me.state == SessionState.Ok && me.account!.Owner && me.account.Caps.Length == Caps.All.Count);
        check("oturum belirteci veritabanında düz saklanmıyor", !File.ReadAllText(Path.Combine(dir, "aria-db.json")).Contains(owner));
        check("üye olmayan giremiyor", (await Login(FakeDiscord.Stranger)).error.Contains("üyesi değil"));
        check("izinsiz üye giremiyor", (await Login(FakeDiscord.Guest)).error.Contains("erişimi verilmemiş"));
        check("sahte state ile oturum açılmıyor", (await Login(FakeDiscord.Owner1, forge: true)).token == "");
        check("uydurma belirteç reddediliyor", (await client.CheckAsync("abc")).state == SessionState.Denied);
        using (var h = new HttpClient())
        {
            var bad = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{host.Port}/health"); bad.Headers.Host = "kotu.example";
            check("yabancı Host başlığı reddediliyor", (await h.SendAsync(bad)).StatusCode == HttpStatusCode.Forbidden);
            var admin = await h.PostAsync($"http://127.0.0.1:{host.Port}/admin/shutdown", null);
            check("yönetim uçları anahtarsız kapalı", admin.StatusCode == HttpStatusCode.Unauthorized);
        }

        // Komutlar (Discord'dan gelen etkileşim olarak)
        int n = 0;
        async Task<string> Slash(string actor, string sub, params (string name, object value)[] args)
        {
            var token = "t" + (++n);
            await fake.Push("INTERACTION_CREATE", new
            {
                id = "i" + n, token, type = 2, guild_id = AriaIds.GuildId, member = new { user = new { id = actor } },
                data = new { name = "arya", options = new[] { new { name = sub, type = 1, options = args.Select(a => new { a.name, a.value }).ToArray() } } }
            });
            (string method, string path, string body) hit = default;
            await Until(() => (hit = fake.Calls.FirstOrDefault(x => x.method == "PATCH" && x.path == $"/webhooks/{AriaIds.ClientId}/{token}/messages/@original")).path != null);
            return hit.path is null ? "(yanıt yok)" : JsonDocument.Parse(hit.body).RootElement.GetProperty("content").GetString()!;
        }
        check("yönetici olmayan komut kullanamıyor", (await Slash(FakeDiscord.Guest, "grant", ("izin", "all"), ("kullanici", FakeDiscord.Guest))).Contains("yalnızca ARIA yöneticileri"));
        check("... ve izin oluşmadı", host.Db.Read(d => d.Grants.Count) == 0);
        check("status bot durumunu gösteriyor", (await Slash(FakeDiscord.Owner1, "status")).Contains("çevrimiçi"));

        foreach (var (sub, extra) in new (string, (string, object)[])[] { ("ban", new (string, object)[0]), ("kick", new (string, object)[0]), ("block", new (string, object)[0]), ("warn", new (string, object)[] { ("neden", "x") }), ("timeout", new (string, object)[] { ("dakika", 5) }) })
            check("yönetici diğer yöneticiye " + sub + " uygulayamıyor", (await Slash(FakeDiscord.Owner1, sub, extra.Prepend(("kullanici", (object)FakeDiscord.Owner2)).ToArray())).Contains("korumalıdır"));
        check("yönetici iznini kaldırma engelli", (await Slash(FakeDiscord.Owner1, "revoke", ("izin", "access"), ("kullanici", FakeDiscord.Owner2))).Contains("korumalıdır"));
        check("korunan işlemler için Discord'a istek gitmedi", !fake.Calls.Any(x => x.path.Contains(FakeDiscord.Owner2) && x.method != "GET"));

        await Slash(FakeDiscord.Owner1, "grant", ("izin", "access"), ("kullanici", FakeDiscord.Guest));
        await Slash(FakeDiscord.Owner2, "grant", ("izin", "ai_chat"), ("kullanici", FakeDiscord.Guest), ("dakika", 60));
        var (guest, _) = await Login(FakeDiscord.Guest);
        var g = await client.CheckAsync(guest);
        check("izin verilen üye yalnızca verilen özelliği alıyor", g.state == SessionState.Ok && !g.account!.Owner && g.account.Caps.SequenceEqual(new[] { "ai_chat" }));
        await Slash(FakeDiscord.Owner1, "grant", ("izin", "files"), ("rol", "777"));
        check("rol izni uygulanıyor", (await client.CheckAsync(guest)).account!.Caps.Contains("files"));
        host.Db.Write(d => { for (int k = 0; k < d.Grants.Count; k++) if (d.Grants[k].Cap == "ai_chat") d.Grants[k] = d.Grants[k] with { Until = DateTime.UtcNow.AddSeconds(-1) }; });
        check("süresi dolan izin düşüyor", !(await client.CheckAsync(guest)).account!.Caps.Contains("ai_chat"));
        await Slash(FakeDiscord.Owner1, "revoke", ("izin", "access"), ("kullanici", FakeDiscord.Guest));
        check("erişim kaldırılınca oturum iptal", (await client.CheckAsync(guest)).state == SessionState.Denied);
        await Slash(FakeDiscord.Owner1, "grant", ("izin", "access"), ("kullanici", FakeDiscord.Guest));
        (guest, _) = await Login(FakeDiscord.Guest);
        var before = fake.Calls.Count(x => x.path.Contains("/bans/"));
        await Slash(FakeDiscord.Owner1, "block", ("kullanici", FakeDiscord.Guest));
        check("ARIA engeli oturumu kesiyor", (await client.CheckAsync(guest)).state == SessionState.Denied);
        check("ARIA engeli Discord banı yapmıyor", fake.Calls.Count(x => x.path.Contains("/bans/")) == before);
        await Slash(FakeDiscord.Owner1, "unblock", ("kullanici", FakeDiscord.Guest));
        (guest, _) = await Login(FakeDiscord.Guest);
        fake.Members.Remove(FakeDiscord.Guest);
        await fake.Push("GUILD_MEMBER_REMOVE", new { guild_id = AriaIds.GuildId, user = new { id = FakeDiscord.Guest } });
        check("sunucudan ayrılanın oturumu siliniyor", await Until(() => !host.Db.Read(d => d.Sessions.Any(s => s.UserId == FakeDiscord.Guest))));
        fake.Members[FakeDiscord.Guest] = new() { "777" };

        // Moderasyon çağrıları
        bool Sent(string method, string path) => fake.Calls.Any(x => x.method == method && x.path == path);
        var gp = $"/guilds/{AriaIds.GuildId}";
        await Slash(FakeDiscord.Owner1, "warn", ("kullanici", FakeDiscord.Guest), ("neden", "deneme uyarısı"));
        check("uyarı geçmişi tutuluyor", (await Slash(FakeDiscord.Owner1, "warnings", ("kullanici", FakeDiscord.Guest))).Contains("deneme uyarısı"));
        await Slash(FakeDiscord.Owner1, "timeout", ("kullanici", FakeDiscord.Guest), ("dakika", 10));
        check("timeout Discord'a gidiyor", fake.Calls.Any(x => x.method == "PATCH" && x.path == $"{gp}/members/{FakeDiscord.Guest}" && x.body.Contains("communication_disabled_until\":\"")));
        await Slash(FakeDiscord.Owner1, "untimeout", ("kullanici", FakeDiscord.Guest));
        check("timeout kaldırılıyor", fake.Calls.Any(x => x.method == "PATCH" && x.body.Contains("communication_disabled_until\":null")));
        await Slash(FakeDiscord.Owner1, "kick", ("kullanici", FakeDiscord.Guest));
        check("kick", Sent("DELETE", $"{gp}/members/{FakeDiscord.Guest}"));
        await Slash(FakeDiscord.Owner1, "ban", ("kullanici", FakeDiscord.Guest));
        check("ban", Sent("PUT", $"{gp}/bans/{FakeDiscord.Guest}"));
        await Slash(FakeDiscord.Owner1, "unban", ("kimlik", FakeDiscord.Guest));
        check("unban", Sent("DELETE", $"{gp}/bans/{FakeDiscord.Guest}"));
        await Slash(FakeDiscord.Owner1, "role", ("kullanici", FakeDiscord.Guest), ("rol", "888"), ("islem", "add"));
        check("rol ekleme", Sent("PUT", $"{gp}/members/{FakeDiscord.Guest}/roles/888"));
        check("işlem geçmişi", (await Slash(FakeDiscord.Owner1, "logs")).Contains("ban"));
        fake.RateLimitOnce = true;
        await Slash(FakeDiscord.Owner1, "user", ("kullanici", FakeDiscord.Guest));
        check("hız sınırında bekleyip yeniden deniyor", !fake.RateLimitOnce);

        // Kalıcılık ve hata durumları
        var reopened = new Database(Path.Combine(dir, "aria-db.json"));
        check("veritabanı yeniden açılınca kayıtlar duruyor", reopened.Read(d => d.Warnings.Count == 1 && d.Sessions.Count >= 1));
        var broken = Path.Combine(dir, "bozuk.json"); File.WriteAllText(broken, "{bozuk");
        bool threw; try { _ = new Database(broken); threw = false; } catch (InvalidDataException) { threw = true; }
        check("bozuk veritabanının üzerine yazılmıyor", threw && File.ReadAllText(broken) == "{bozuk");
        var sf = Path.Combine(dir, "s.bin");
        byte[] Flip(byte[] b) => b.Select(x => (byte)(x ^ 0x5A)).ToArray();
        secrets.Save(sf, Flip);
        check("gizli bilgiler şifreleyiciden geçerek saklanıyor", !File.ReadAllText(sf).Contains("test-secret") && Secrets.Load(sf, Flip).ClientSecret == "test-secret");
        check("log dosyasında gizli bilgi yok", !File.ReadAllText(Path.Combine(dir, "server.log")) .Contains("test-secret") && !File.ReadAllText(Path.Combine(dir, "server.log")).Contains(owner));

        await client.LogoutAsync(owner);
        check("çıkış yapılan oturum geçersiz", (await client.CheckAsync(owner)).state == SessionState.Denied);
        check("panel botu durdurabiliyor", (await client.AdminAsync("bot/stop")).Contains("durduruldu") && host.Gateway.State == "kapalı");
        fake.CloseWith = 4004;
        await client.AdminAsync("bot/start");
        check("geçersiz token'da sürekli denemiyor", await Until(() => host.Gateway.State.Contains("token geçersiz")) && await Until(() => !host.Gateway.Running));
        secrets.BotToken = "";
        check("ayar yoksa giriş kapalı", (await client.StartLoginAsync()).error.Contains("ayarlanmamış"));
        await client.AdminAsync("shutdown");
        check("sunucu panelden kapatılıyor", await Until(() => host.Stopped.IsCompleted) && !await client.IsUpAsync());
    }
}
