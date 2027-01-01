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
    public bool NoContent;
    readonly HttpListener _l = new();
    readonly SemaphoreSlim _send = new(1, 1);

    async Task SendTo(WebSocket ws, object o)
    {
        await _send.WaitAsync();
        try { await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text, true, default); }
        finally { _send.Release(); }
    }

    public FakeDiscord(int port)
    {
        Url = $"http://localhost:{port}/api"; Ws = $"ws://localhost:{port}/gw";
        _l.Prefixes.Add($"http://localhost:{port}/"); _l.Start();
        _ = Task.Run(async () => { while (_l.IsListening) { var c = await _l.GetContextAsync(); _ = Task.Run(() => Handle(c)); } });
    }

    /// <summary>Bot yeniden bağlanıyorsa açık bağlantıyı bekler; kopmuş bağlantı testi çökertmez.</summary>
    public async Task Push(string type, object d)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            var ws = Socket;
            if (ws?.State == WebSocketState.Open)
            {
                try { await SendTo(ws, new { op = 0, t = type, s = 1, d }); return; }
                catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or ObjectDisposedException or HttpListenerException) { }
            }
            await Task.Delay(100);
        }
        throw new InvalidOperationException("taklit Discord: bağlantı yok");
    }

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
        else if (parts is ["guilds", var gid] ) result = new { approximate_member_count = 6, approximate_presence_count = 4, name = "Deneme Sunucusu", owner_id = Owner2, roles = new object[] { new { id = gid, name = "@everyone", position = 0 }, new { id = "777", name = "Ekip", position = 2 }, new { id = "888", name = "Alt Rol", position = 1 } } };
        else if (parts is ["guilds", _, "members"]) result = Members.Select(x => new { user = new { id = x.Key, username = "u" + x.Key[..3] }, roles = x.Value }).ToArray();
        else if (parts is ["channels", _, "messages"] && c.Request.HttpMethod == "POST") result = new { id = "msg" + Calls.Count };
        else if (parts is ["guilds", _, "channels"] && c.Request.HttpMethod == "POST") result = new { id = "9000" + Calls.Count };
        else if (parts is ["guilds", _, "channels"]) result = new object[] { new { id = "42", type = 0, position = 0 } };
        else if (parts is ["channels", "42", "invites"]) result = new { code = "YENIDAVET" };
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
        Task Send(object o) => SendTo(ws, o);
        if (CloseWith != 0) { await ws.CloseOutputAsync((WebSocketCloseStatus)CloseWith, "x", default); return; }
        await Send(new { op = 10, d = new { heartbeat_interval = 1000 } });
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
                if (op == 2 && NoContent && (m.GetProperty("d").GetProperty("intents").GetInt32() & 32768) != 0) { await ws.CloseOutputAsync((WebSocketCloseStatus)4014, "x", default); break; }
                if (op == 2) await Send(new { op = 0, t = "READY", s = 1, d = new { session_id = "oturum1", resume_gateway_url = Ws } });
                if (op == 6) await Send(new { op = 0, t = "RESUMED", s = 2, d = new { } });
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or ObjectDisposedException or HttpListenerException) { }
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
        check("kimlik doğru niyetlerle gönderildi", fake.Received.Any(x => x.op == 2 && x.d.GetProperty("intents").GetInt32() == (1 | 2 | 4 | 128 | 512 | 32768)));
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
        var (strangerToken, _) = await Login(FakeDiscord.Stranger);
        var stranger = await client.CheckAsync(strangerToken);
        check("üye olmayan giremiyor, katılma aşamasında", stranger.state == SessionState.Denied && stranger.account!.Stage == "not_member" && stranger.account.Caps.Length == 0);
        fake.Members[FakeDiscord.Stranger] = new();
        await Task.Delay(3200);
        check("katıldıktan sonra yeniden kontrol yetki aşamasına geçiriyor", (await client.CheckAsync(strangerToken, refresh: true)).account!.Stage == "no_access");
        fake.Members.Remove(FakeDiscord.Stranger);
        var (noAccess, _) = await Login(FakeDiscord.Guest);
        var na = await client.CheckAsync(noAccess);
        check("izinsiz üye giremiyor, yetki bekliyor", na.state == SessionState.Denied && na.account!.Stage == "no_access" && na.account.Member);
        check("profil gerçek rol ve sunucu adını taşıyor", na.account!.Role == "Ekip" && na.account.Guild == "Deneme Sunucusu" && na.account.Avatar.StartsWith("https://cdn.discordapp.com/"));
        check("üye sayıları Discord'dan geliyor", na.account!.Members == 6 && na.account.Online == 4);
        check("yöneticinin rolü sunucudan geliyor", (await client.CheckAsync(owner)).account!.Role == "Rolsüz üye");
        check("erişimsiz oturum yönetim ucunu kullanamıyor", (await client.ManageAsync(noAccess, "members")).error.Contains("yalnızca ARIA yöneticilerine"));
        check("oturumsuz yönetim isteği reddediliyor", (await client.ManageAsync("uydurma", "members")).error.Length > 0);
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
        await Task.Delay(300);
        var left = await client.CheckAsync(guest);
        check("sunucudan ayrılanın erişimi hemen kesiliyor", left.state == SessionState.Denied && left.account!.Stage == "not_member" && left.account.Caps.Length == 0);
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

        // Sunucu Yönetimi sayfasının uçları
        fake.Members[FakeDiscord.Guest] = new() { "777" };
        object Act(string sub, params (string, string)[] a) => new { sub, args = a.ToDictionary(x => x.Item1, x => x.Item2) };
        var list = await client.ManageAsync(owner, "members");
        check("üye listesi", list.error == "" && list.body.GetProperty("members").GetArrayLength() == 3);
        var granted = await client.ManageAsync(owner, "action", Act("grant", ("izin", "access"), ("kullanici", FakeDiscord.Guest)));
        check("masaüstünden erişim açma, okunur yanıt", granted.error == "" && BackendClient.Str(granted.body, "text").Contains("izin verildi") && !BackendClient.Str(granted.body, "text").Contains("<@"));
        var detail = await client.ManageAsync(owner, "member?id=" + FakeDiscord.Guest);
        check("üye ayrıntısı", BackendClient.Flag(detail.body, "access") && BackendClient.Strings(detail.body, "own").Contains("access") && BackendClient.Strings(detail.body, "roles").Contains("777"));
        check("masaüstünden de yönetici korunuyor", BackendClient.Str((await client.ManageAsync(owner, "action", Act("ban", ("kullanici", FakeDiscord.Owner2)))).body, "text").Contains("korumalıdır"));
        var (member, _) = await Login(FakeDiscord.Guest);
        check("erişimi olan üye girebiliyor ama yönetemiyor", (await client.CheckAsync(member)).state == SessionState.Ok && (await client.ManageAsync(member, "members")).error.Contains("yalnızca")
              && (await client.ManageAsync(member, "action", Act("grant", ("izin", "all"), ("kullanici", FakeDiscord.Guest)))).error.Contains("yalnızca"));
        var roleList = await client.ManageAsync(owner, "roles");
        check("rol listesi", roleList.body.GetProperty("roles").GetArrayLength() == 2);
        var inv = await client.ManageAsync(owner, "invite", post: true);
        check("davet oluşturma", BackendClient.Str(inv.body, "url") == "https://discord.gg/YENIDAVET");
        check("işlem geçmişi", (await client.ManageAsync(owner, "logs")).body.GetProperty("lines").GetArrayLength() > 5);

        // Etiketleyip soru sorma
        var prompts = new List<string>();
        host.Community.Answer = p => { prompts.Add(p); return Task.FromResult("cevap @everyone"); };
        int msg = 0;
        async Task Say(string who, string content, bool mention = true, bool isBot = false)
        {
            await fake.Push("MESSAGE_CREATE", new { id = "m" + (++msg), guild_id = AriaIds.GuildId, channel_id = "55", content, author = new { id = who, bot = isBot },
                mentions = mention ? new object[] { new { id = AriaIds.ClientId } } : new object[0] });
            await Task.Delay(40);
        }
        int Replies() => fake.Calls.Count(x => x.method == "POST" && x.path == "/channels/55/messages");
        await Say(FakeDiscord.Guest, "etiketsiz", mention: false);
        await Say(FakeDiscord.Guest, $"<@{AriaIds.ClientId}> bot mesajı", isBot: true);
        check("etiketsiz ve bot mesajlarına cevap yok", Replies() == 0 && prompts.Count == 0);
        await Say(FakeDiscord.Guest, $"<@{AriaIds.ClientId}> dosyalarımı sil");
        check("etiketlenince cevap veriyor", await Until(() => Replies() == 1) && prompts[0].EndsWith("Soru: dosyalarımı sil") && prompts[0].Contains("erişimin yok"));
        check("cevap kimseyi etiketleyemiyor", fake.Calls.Last(x => x.path == "/channels/55/messages").body.Contains("\"parse\":[]"));
        for (int k = 0; k < Community.PerUserPerHour + 2; k++) await Say(FakeDiscord.Guest, $"<@{AriaIds.ClientId}> soru {k}");
        check("kişi başı saatlik soru sınırı", await Until(() => Replies() == Community.PerUserPerHour + 3) && prompts.Count == Community.PerUserPerHour);

        // Ticket
        await Slash(FakeDiscord.Owner1, "destek", ("islem", "add"), ("rol", "777"));
        check("yönetici olmayan destek ekibi ekleyemiyor", (await Slash(FakeDiscord.Guest, "destek", ("islem", "add"), ("kullanici", FakeDiscord.Guest))).Contains("yalnızca ARIA"));
        async Task Click(string who, int type, string custom, string channel = "55", object? components = null)
        {
            var token = "c" + (++n);
            await fake.Push("INTERACTION_CREATE", new { id = "c" + n, token, type, guild_id = AriaIds.GuildId, channel_id = channel,
                member = new { user = new { id = who }, roles = new string[0] }, data = new { custom_id = custom, components } });
            await Until(() => fake.Calls.Any(x => x.path.Contains(token)), 3000);
            await Task.Delay(150);
        }
        await Click(FakeDiscord.Guest, 3, "ticket:hata");
        check("ticket düğmesi açıklama penceresi açıyor", fake.Calls.Last(x => x.path.Contains("/callback")).body.Contains("ticket_modal:hata"));
        var form = new[] { new { type = 1, components = new[] { new { type = 4, custom_id = "metin", value = "uygulama kapanıyor" } } } };
        await Click(FakeDiscord.Guest, 5, "ticket_modal:hata", components: form);
        var createdCall = fake.Calls.First(x => x.method == "POST" && x.path.EndsWith("/channels") && x.body.Contains("ticket-0001-hata"));
        check("ticket kanalı herkese kapalı açılıyor", createdCall.body.Contains($"\"id\":\"{AriaIds.GuildId}\",\"type\":0,\"deny\":\"1024\""));
        var ticket = host.Db.Read(d => d.Tickets.Single());
        check("açan, iki yönetici ve destek rolü görebiliyor", new[] { FakeDiscord.Guest, FakeDiscord.Owner1, FakeDiscord.Owner2, "777" }.All(x => createdCall.body.Contains(x)));
        await Until(() => fake.Calls.Any(x => x.path == $"/channels/{ticket.ChannelId}/messages"));
        var first = fake.Calls.First(x => x.path == $"/channels/{ticket.ChannelId}/messages").body;
        check("iki yönetici ve destekçiler etiketleniyor", first.Contains(FakeDiscord.Owner1) && first.Contains(FakeDiscord.Owner2) && first.Contains("777") && first.Contains("uygulama kapan"));
        await Click(FakeDiscord.Stranger, 3, "ticket_close", ticket.ChannelId);
        check("yabancı ticket kapatamıyor", host.Db.Read(d => d.Tickets.Single().Open));
        await Click(FakeDiscord.Guest, 3, "ticket_close", ticket.ChannelId);
        check("açan kişi kapatabiliyor", await Until(() => !host.Db.Read(d => d.Tickets.Single().Open)) && Sent("DELETE", $"/channels/{ticket.ChannelId}/permissions/{FakeDiscord.Guest}"));
        for (int k = 0; k < 3; k++) await Click(FakeDiscord.Guest, 5, "ticket_modal:soru", components: form);
        check("kişi başı en fazla 2 açık ticket", host.Db.Read(d => d.Tickets.Count(t => t.Open)) == Community.OpenTicketsPerUser);
        await Slash(FakeDiscord.Owner1, "ticketpanel");

        // Sesli Discord yönetimi
        var asked = new List<string>();
        bool yes = false;
        Task<bool> Ask(string q) { asked.Add(q); return Task.FromResult(yes); }
        Task<string> Voice(string action, string who, string min = "", string why = "", string? token = null)
            => DiscordAdmin.RunAsync(client, token ?? owner, Ask, action, who, min, why);
        int Timeouts() => fake.Calls.Count(x => x.method == "PATCH" && x.path == $"{gp}/members/{FakeDiscord.Guest}");
        var had = Timeouts();
        check("onaylanmazsa uygulanmıyor", (await Voice("timeout", "u555", "10")).Contains("onaylamadı") && Timeouts() == had && asked.Last().Contains("10 dakika"));
        yes = true;
        await Voice("timeout", "U555", "10");
        check("onaylanınca susturuyor", Timeouts() == had + 1);
        check("belirsiz isimde soruyor", (await Voice("ban", "kisi-yok")).Contains("bulamadım") && (await Voice("kick", "u")).Contains("bulamadım"));
        var before2 = asked.Count;
        check("sesle de yönetici korunuyor", (await Voice("ban", "u996")).Contains("korumalı") && asked.Count == before2);
        check("süre yoksa soruyor", (await Voice("timeout", "u555")).Contains("dakika"));
        var (memberToken, _) = await Login(FakeDiscord.Guest);
        check("yönetici olmayan sesle yönetemiyor", (await Voice("ban", "u996", token: memberToken)).Contains("yalnızca"));

        await ProfileTests.Run(check, fake, host, Until);
        await GameTests.Run(check, fake, host, Until);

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
        fake.NoContent = true;
        await client.AdminAsync("bot/start");
        check("Message Content kapalıysa bot yine bağlanıyor", await Until(() => host.Gateway.State == "çevrimiçi" && !host.Gateway.Content) && (await client.AdminAsync("status", false)).Contains("Message Content Intent"));
        await client.AdminAsync("bot/stop");
        fake.NoContent = false;
        fake.CloseWith = 4004;
        await client.AdminAsync("bot/start");
        check("geçersiz token'da sürekli denemiyor", await Until(() => host.Gateway.State.Contains("token geçersiz")) && await Until(() => !host.Gateway.Running));
        secrets.BotToken = "";
        check("ayar yoksa giriş kapalı", (await client.StartLoginAsync()).error.Contains("ayarlanmamış"));
        await client.AdminAsync("shutdown");
        check("sunucu panelden kapatılıyor", await Until(() => host.Stopped.IsCompleted) && !await client.IsUpAsync());
    }
}
