using System.Security.Cryptography.X509Certificates;
using System.Net.Security;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aria;

/// <summary>
/// Telefondan kontrol: aynı Wi-Fi ağındaki telefon, QR kodla açtığı sayfadan Aria'ya yazar.
/// Sadece yerel ağdan (özel IP) bağlantı kabul eder, her istek gizli anahtar ister. İnternete açılmaz.
/// </summary>
public sealed class RemoteServer : IDisposable
{
    TcpListener? _listener;
    CancellationTokenSource? _cts;
    readonly Dictionary<string, (DateTime start, int count)> _rate = new();

    public int Port { get; private set; }
    public RemoteDevices Devices = new();
    public bool IsRunning => _listener != null;
    public DateTime LastRequest { get; private set; } = DateTime.MinValue;
    // İkinci parametre her zaman isteği yapan eşleşmiş cihazın kimliğidir.
    public Func<string, string, Task<string>>? Ask;
    public Func<string, string, Task<string>>? Command;
    public Func<string>? Status;
    public Func<int, int, byte[]?>? Screen;
    public Func<string, Task<string>>? Input;
    public Func<string>? StatsJson;
    public Func<Task<string>>? Apps;
    public Func<string>? Windows;
    public Func<string, string, Task<string>>? OpenApp;
    public Func<string>? Routines;
    public Func<string, string, Task<string>>? RunRoutine;
    /// <summary>Gerekirse bilgisayarda onay penceresi açar. Atanmamışsa her şey reddedilir.</summary>
    public Func<RemoteNeed, string, Task<bool>>? Authorize;
    /// <summary>Pencere açmadan "izin hâlâ geçerli mi" sorusu; canlı yayın her karede sorar.</summary>
    public Func<RemoteNeed, string, bool>? StillAllowed;
    /// <summary>Atanmadan sunucu hiçbir isteğe cevap vermez.</summary>
    public X509Certificate2? Certificate;
    readonly Dictionary<string, CancellationTokenSource> _streams = new();
    readonly Dictionary<string, (DateTime start, int count)> _fails = new();
    public Action? Disconnect;

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    public static string LocalIp()
    {
        var all = new List<string>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = n.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (var u in props.UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork) all.Add(u.Address.ToString());
            }
        }
        catch { }
        return all.FirstOrDefault(a => a.StartsWith("192.168.") || a.StartsWith("10.") || IsPrivate172(a)) ?? all.FirstOrDefault() ?? "127.0.0.1";
    }

    static bool IsPrivate172(string a)
    {
        var p = a.Split('.');
        return p.Length == 4 && p[0] == "172" && int.TryParse(p[1], out var s) && s >= 16 && s <= 31;
    }

    static bool IsCarrierRange(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == AddressFamily.InterNetwork && b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    /// <summary>
    /// Ev ağı her zaman; 100.64.0.0/10 ise yalnızca istek bu bilgisayarın Tailscale adresine geldiyse kabul edilir.
    /// </summary>
    public static bool IsAllowedPeer(IPAddress remote, IPAddress local, Func<IPAddress, bool> isTailscale)
    {
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        return IsPrivate(remote) || (IsCarrierRange(remote) && IsCarrierRange(local) && isTailscale(local));
    }

    public static IPAddress? TailscaleAddress()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                            && (n.Name + " " + n.Description).Contains("Tailscale", StringComparison.OrdinalIgnoreCase))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address).FirstOrDefault(IsCarrierRange);
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { return null; }
    }

    static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    public bool Start(int preferred = 8765)
    {
        if (_listener != null) return true;
        for (int p = preferred; p < preferred + 10; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Any, p);
                l.Start();
                _listener = l;
                Port = p;
                _cts = new CancellationTokenSource();
                _ = AcceptLoop(l, _cts.Token);
                return true;
            }
            catch { }
        }
        return false;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    public void Dispose() => Stop();

    async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(c));
        }
    }

    sealed class Req
    {
        public string Method = "", Path = "", Query = "", Body = "";
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
    }

    static async Task<Req?> ReadAsync(Stream s)
    {
        var buf = new List<byte>();
        var one = new byte[1024];
        int headerEnd = -1;
        while (headerEnd < 0 && buf.Count < 16384)
        {
            int n = await s.ReadAsync(one, 0, one.Length);
            if (n <= 0) return null;
            for (int i = 0; i < n; i++) buf.Add(one[i]);
            var arr = buf.ToArray();
            for (int i = 3; i < arr.Length; i++)
                if (arr[i - 3] == 13 && arr[i - 2] == 10 && arr[i - 1] == 13 && arr[i] == 10) { headerEnd = i + 1; break; }
        }
        if (headerEnd < 0) return null;
        var head = Encoding.UTF8.GetString(buf.GetRange(0, headerEnd).ToArray());
        var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var r = new Req { Method = first[0] };
        var target = first[1];
        int q = target.IndexOf('?');
        r.Path = q < 0 ? target : target[..q];
        r.Query = q < 0 ? "" : target[(q + 1)..];
        foreach (var l in lines.Skip(1))
        {
            int c = l.IndexOf(':');
            if (c > 0) r.Headers[l[..c].Trim()] = l[(c + 1)..].Trim();
        }
        int len = r.Headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var v) ? Math.Min(v, 16384) : 0;
        var body = buf.Skip(headerEnd).ToList();
        while (body.Count < len)
        {
            int n = await s.ReadAsync(one, 0, one.Length);
            if (n <= 0) break;
            for (int i = 0; i < n; i++) body.Add(one[i]);
        }
        r.Body = Encoding.UTF8.GetString(body.Take(len).ToArray());
        return r;
    }

    static async Task WriteAsync(Stream s, int code, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = code switch { 200 => "OK", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 429 => "Too Many Requests", _ => "Error" };
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        var h = Encoding.ASCII.GetBytes(head);
        await s.WriteAsync(h, 0, h.Length);
        await s.WriteAsync(bytes, 0, bytes.Length);
    }

    static async Task WriteBytesAsync(Stream s, int code, string type, byte[] body)
    {
        var head = $"HTTP/1.1 {code} OK\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        var h = Encoding.ASCII.GetBytes(head);
        await s.WriteAsync(h, 0, h.Length);
        await s.WriteAsync(body, 0, body.Length);
    }

    static string Json(object o) => JsonSerializer.Serialize(o);
    static Task Forbidden(Stream s) => WriteAsync(s, 403, "application/json", Json(new { error = "izin yok" }));

    bool TooMany(string ip)
    {
        lock (_rate)
        {
            var now = DateTime.Now;
            if (!_rate.TryGetValue(ip, out var e) || (now - e.start).TotalSeconds > 10) e = (now, 0);
            e.count++;
            _rate[ip] = e;
            return e.count > 400; // saniyede ortalama 40 istek
        }
    }

    /// <summary>Yanlış anahtar deneyen cihaz: 60 saniyede 10 hatadan sonra kilitlenir.</summary>
    bool Locked(string ip)
    {
        lock (_fails) return _fails.TryGetValue(ip, out var e) && e.count >= 10 && (DateTime.Now - e.start).TotalSeconds < 60;
    }

    void Failed(string ip)
    {
        lock (_fails)
        {
            var now = DateTime.Now;
            if (!_fails.TryGetValue(ip, out var e) || (now - e.start).TotalSeconds >= 60) e = (now, 0);
            e.count++;
            _fails[ip] = e;
        }
    }

    async Task<bool> Allowed(RemoteNeed need, string ip)
        => need == RemoteNeed.None || (need != RemoteNeed.Never && Authorize != null && await Authorize(need, ip));

    /// <summary>
    /// Tek bağlantı üzerinden canlı ekran: her kare 4 bayt uzunluk + JPEG. Ekran değişmediyse kare gönderilmez,
    /// 2 saniyede bir sıfır uzunluklu "buradayım" işareti gider. Yavaş ağda yazma beklediği için kare birikmez.
    /// </summary>
    async Task StreamAsync(Stream s, string ip, int quality, int width, int fps)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts?.Token ?? CancellationToken.None);
        lock (_streams)
        {
            if (_streams.TryGetValue(ip, out var old)) old.Cancel(); // telefon başına tek yayın
            _streams[ip] = cts;
        }
        try
        {
            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/x-aria-frames\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            await s.WriteAsync(head, cts.Token);
            byte[]? last = null;
            var lastSent = DateTime.MinValue;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!cts.IsCancellationRequested && (StillAllowed?.Invoke(RemoteNeed.Screen, ip) ?? false))
            {
                var started = clock.ElapsedMilliseconds;
                var jpg = Screen!(quality, width);
                if (jpg is null) break;
                var hash = SHA256.HashData(jpg);
                bool changed = last is null || !hash.AsSpan().SequenceEqual(last);
                if (changed || (DateTime.Now - lastSent).TotalSeconds >= 2)
                {
                    var body = changed ? jpg : Array.Empty<byte>();
                    var len = new byte[4];
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len, body.Length);
                    using var slow = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    slow.CancelAfter(8000);
                    await s.WriteAsync(len, slow.Token);
                    await s.WriteAsync(body, slow.Token);
                    last = hash;
                    lastSent = DateTime.Now;
                }
                var wait = 1000 / fps - (int)(clock.ElapsedMilliseconds - started);
                await Task.Delay(Math.Max(5, wait), cts.Token);
            }
        }
        finally
        {
            lock (_streams) if (_streams.TryGetValue(ip, out var cur) && cur == cts) _streams.Remove(ip);
        }
    }

    async Task HandleAsync(TcpClient c)
    {
        using (c)
        {
            try
            {
                c.ReceiveTimeout = 8000; c.SendTimeout = 8000;
                var ip = ((IPEndPoint)c.Client.RemoteEndPoint!).Address;
                var local = ((IPEndPoint)c.Client.LocalEndPoint!).Address;
                if (!IsAllowedPeer(ip, local, a => a.Equals(TailscaleAddress()))) return;
                Stream s = c.GetStream();
                if (Certificate is null) return; // şifresiz bağlantı kabul edilmez
                using var tls = new SslStream(s, false);
                using (var handshake = new CancellationTokenSource(8000))
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate }, handshake.Token);
                s = tls;
                var reading = ReadAsync(s);
                if (await Task.WhenAny(reading, Task.Delay(8000)) != reading) return;
                var req = await reading;
                if (req is null) return;
                if (TooMany(ip.ToString())) { await WriteAsync(s, 429, "application/json", Json(new { error = "çok hızlı" })); return; }

                if (req.Method == "GET" && (req.Path == "/" || req.Path == "/index.html"))
                {
                    await WriteAsync(s, 200, "text/html; charset=utf-8", RemotePage.Html);
                    return;
                }

                var client = (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
                if (Locked(client)) { await WriteAsync(s, 429, "application/json", Json(new { error = "çok fazla hatalı deneme" })); return; }
                req.Headers.TryGetValue("X-Aria-Token", out var tok);
                if (req.Method == "POST" && req.Path == "/api/pair")
                {
                    string code = "", name = "";
                    try
                    {
                        using var pd = JsonDocument.Parse(req.Body);
                        code = pd.RootElement.GetProperty("code").GetString() ?? "";
                        name = pd.RootElement.GetProperty("name").GetString() ?? "";
                    }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
                    var paired = Devices.Pair(code, name, tok ?? "");
                    if (paired is null)
                    {
                        Failed(client);
                        await WriteAsync(s, 401, "application/json", Json(new { error = "QR kodunun süresi dolmuş ya da kullanılmış" }));
                        return;
                    }
                    await WriteAsync(s, 200, "application/json", Json(new { token = paired.Value.token }));
                    return;
                }
                var qs = req.Query.Split('&').Select(p => p.Split('=')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                var device = Devices.Authenticate(tok ?? "");
                if (device is null)
                {
                    Failed(client);
                    await Task.Delay(400);
                    await WriteAsync(s, 401, "application/json", Json(new { error = "yetkisiz" }));
                    return;
                }
                LastRequest = DateTime.Now;
                // Onaylar ve yayınlar IP'ye değil eşleşmiş cihaza bağlıdır.
                client = device.Id;

                if (req.Path == "/api/status")
                {
                    await WriteAsync(s, 200, "application/json", Json(new { name = "Aria", status = Status?.Invoke() ?? "" }));
                    return;
                }
                if (req.Method == "POST" && req.Path == "/api/ask" && Ask != null)
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    if (text.Trim().Length == 0) { await WriteAsync(s, 200, "application/json", Json(new { reply = "" })); return; }
                    var reply = await Ask(text.Trim(), client);
                    await WriteAsync(s, 200, "application/json", Json(new { reply }));
                    return;
                }
                if (req.Method == "POST" && req.Path == "/api/cmd" && Command != null)
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var cmd = doc.RootElement.TryGetProperty("cmd", out var t) ? t.GetString() ?? "" : "";
                    if (!await Allowed(RemotePolicy.ForCommand(cmd), client)) { await Forbidden(s); return; }
                    var result = await Command(cmd, client);
                    await WriteAsync(s, 200, "application/json", Json(new { result }));
                    return;
                }
                int Qi(string k, int def, int lo, int hi) => qs.TryGetValue(k, out var v) && int.TryParse(v, out var n) ? Math.Clamp(n, lo, hi) : def;
                string Field(string name)
                {
                    try { using var d = JsonDocument.Parse(req.Body); return d.RootElement.TryGetProperty(name, out var v) ? v.GetString() ?? "" : ""; }
                    catch { return ""; }
                }

                if (req.Path == "/api/stats" && StatsJson != null) { await WriteAsync(s, 200, "application/json", StatsJson()); return; }
                if (req.Path == "/api/stream" && Screen != null)
                {
                    if (!await Allowed(RemoteNeed.Screen, client)) { await Forbidden(s); return; }
                    await StreamAsync(s, client, Qi("q", 55, 20, 90), Qi("w", 1000, 240, 1920), Qi("fps", 8, 1, 15));
                    return;
                }
                if (req.Path == "/api/screen" && Screen != null)
                {
                    if (!await Allowed(RemoteNeed.Screen, client)) { await Forbidden(s); return; }
                    var jpg = Screen(Qi("q", 55, 20, 90), Qi("w", 1000, 240, 1920));
                    if (jpg is null) { await WriteAsync(s, 500, "application/json", Json(new { error = "ekran alınamadı" })); return; }
                    await WriteBytesAsync(s, 200, "image/jpeg", jpg);
                    return;
                }
                if (req.Method == "POST" && req.Path == "/api/input" && Input != null)
                {
                    if (!await Allowed(RemoteNeed.Control, client)) { await Forbidden(s); return; }
                    await WriteAsync(s, 200, "application/json", Json(new { result = await Input(req.Body) }));
                    return;
                }
                if (req.Path == "/api/apps" && Apps != null)
                {
                    if (!await Allowed(RemoteNeed.Control, client)) { await Forbidden(s); return; }
                    await WriteAsync(s, 200, "application/json", await Apps()); return;
                }
                if (req.Path == "/api/windows" && Windows != null)
                {
                    if (!await Allowed(RemoteNeed.Screen, client)) { await Forbidden(s); return; }
                    await WriteAsync(s, 200, "application/json", Windows()); return;
                }
                if (req.Method == "POST" && req.Path == "/api/open" && OpenApp != null)
                {
                    if (!await Allowed(RemoteNeed.Control, client)) { await Forbidden(s); return; }
                    await WriteAsync(s, 200, "application/json", Json(new { result = await OpenApp(Field("name"), client) })); return;
                }
                if (req.Path == "/api/routines" && Routines != null)
                {
                    if (!await Allowed(RemoteNeed.Control, client)) { await Forbidden(s); return; }
                    await WriteAsync(s, 200, "application/json", Routines()); return;
                }
                if (req.Method == "POST" && req.Path == "/api/routine" && RunRoutine != null)
                {
                    if (!await Allowed(RemoteNeed.Control, client)) { await Forbidden(s); return; }
                    await WriteAsync(s, 200, "application/json", Json(new { result = await RunRoutine(Field("name"), client) })); return;
                }
                if (req.Path == "/api/disconnect") { Disconnect?.Invoke(); await WriteAsync(s, 200, "application/json", Json(new { result = "Bağlantı kesildi." })); return; }
                await WriteAsync(s, 404, "application/json", Json(new { error = "yok" }));
            }
            catch { }
        }
    }
}

public static class RemotePage
{
    public const string Html = """
<!doctype html>
<html lang="tr"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#07040f"><title>Aria</title>
<style>
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}body{margin:0;background:#07040f radial-gradient(circle at 50% -10%,#2a1260,#07040f 60%);color:#f1ebff;font-family:system-ui,Segoe UI,sans-serif;height:100vh;display:flex;flex-direction:column}
header{padding:14px 16px 6px;display:flex;align-items:center;gap:12px}
.logo{width:38px;height:38px;border-radius:12px;background:linear-gradient(135deg,#8b5cf6,#c084fc);display:grid;place-items:center;font-weight:700;color:#12062b}
h1{font-size:18px;margin:0;letter-spacing:4px}small{color:#b9a6e8;display:block;letter-spacing:1px;font-size:10px}
#st{margin-left:auto;font-size:12px;color:#c084fc}
#tabs{display:flex;gap:8px;padding:6px 16px}#tabs button{flex:1;background:#150b2e;border:1px solid #6d3fd455;color:#cdbcf5;padding:9px;border-radius:12px;font-size:13px}#tabs .on{background:#6d3fd4;color:#fff}
section{flex:1;min-height:0;display:flex;flex-direction:column}section[hidden]{display:none}
#log{flex:1;overflow:auto;padding:10px 16px;display:flex;flex-direction:column;gap:8px}
.b{max-width:86%;padding:10px 14px;border-radius:14px;font-size:15px;line-height:1.4;white-space:pre-wrap;word-break:break-word}
.me{align-self:flex-end;background:#6d3fd466;border:1px solid #8b5cf666}.ai{align-self:flex-start;background:#150b2ecc;border:1px solid #6d3fd455}
.grid{display:grid;grid-template-columns:repeat(4,1fr);gap:8px;padding:6px 16px}
.grid button,.keys button{background:#1c0f3d;border:1px solid #6d3fd455;color:#e3d6ff;padding:10px 4px;border-radius:12px;font-size:12.5px}
.grid button:active,.keys button:active{background:#8b5cf6}
form{display:flex;gap:8px;padding:8px 16px calc(14px + env(safe-area-inset-bottom))}
input{flex:1;background:#0f0722;border:1px solid #8b5cf666;color:#f1ebff;border-radius:22px;padding:13px 16px;font-size:16px;outline:none;min-width:0}
form button{background:linear-gradient(90deg,#c084fc,#8b5cf6);border:0;border-radius:22px;padding:0 20px;font-weight:700;color:#12062b}
#wrap{flex:1;min-height:0;display:flex;align-items:center;justify-content:center;padding:6px 10px}
#img{max-width:100%;max-height:100%;border-radius:12px;border:1px solid #8b5cf6aa;touch-action:none;background:#000}
.keys{display:flex;flex-wrap:wrap;gap:6px;padding:6px 16px}.keys button{flex:1 0 22%}
#scrst{padding:0 16px 4px;color:#b9a6e8;font-size:12px}
#stats{padding:12px 16px;display:grid;grid-template-columns:1fr 1fr;gap:10px;overflow:auto}
.c{background:#150b2ecc;border:1px solid #6d3fd455;border-radius:14px;padding:12px}.c b{display:block;font-size:22px;margin-top:4px}.c span{color:#b9a6e8;font-size:12px}
/* masaüstüyle aynı neon-mor kimlik */
body{background:#0a0316 linear-gradient(160deg,#0a0316 0%,#150530 60%,#2a0a5e 100%) fixed}
header{border-bottom:1px solid #9a3dff55;padding-bottom:12px}
.logo{background:linear-gradient(135deg,#9b30ff,#5b17d6);color:#fff;border:1px solid #c084fc;box-shadow:0 0 18px #992fffaa;font-size:20px}
#tabs button{border-color:#9a3dff80;background:#160429b0}#tabs .on{background:linear-gradient(135deg,#9b30ff,#5b17d6);box-shadow:0 0 14px #992fff88}
.grid button,.keys button{background:#160429b0;border-color:#9a3dff80}
</style></head><body>
<header><div class="logo">A</div><div><h1>ARIA</h1><small>TELEFON KONTROLÜ</small></div><span id="st">bağlanıyor…</span></header>
<div id="tabs"><button data-p="chat" class="on">Sohbet</button><button data-p="scr">Ekran</button><button data-p="sys">Sistem</button></div>

<section id="chat"><div id="log"></div>
<div class="grid">
<button data-c="play_pause">⏯ Müzik</button><button data-c="next">⏭ Sonraki</button><button data-c="volume_down">🔉 Ses −</button><button data-c="volume_up">🔊 Ses +</button>
<button data-c="mute">🔇 Sessiz</button><button data-c="plugin_start:Marx">⚡ Marx</button><button data-c="game_on">🎮 Oyun</button><button data-c="lock">🔒 Kilitle</button>
</div>
<form id="f"><input id="q" placeholder="Aria'ya yaz…" autocomplete="off"><button>Gönder</button></form></section>

<section id="scr" hidden>
<div id="wrap"><img id="img" draggable="false" alt=""></div>
<div id="scrst">Ekran kapalı</div>
<div class="keys">
<button data-r="right">Sağ tık</button><button data-r="double">Çift tık</button><button data-w="120">▲</button><button data-w="-120">▼</button>
<button data-k="esc">Esc</button><button data-k="enter">Enter</button><button data-k="backspace">⌫</button><button data-k="tab">Tab</button>
<button data-k="win">Win</button><button data-k="alt+tab">Alt+Tab</button><button data-m="play_pause">⏯</button><button data-m="next">⏭</button>
</div>
<form id="tf"><input id="tt" placeholder="Bilgisayara yaz…" autocomplete="off"><button>Yaz</button></form></section>

<section id="sys" hidden><div id="stats"></div></section>

<script>
let t=localStorage.getItem('dt')||'';
const code=new URLSearchParams(location.hash.slice(1)).get('p');if(code)history.replaceState(null,'',location.pathname);
// QR'daki tek kullanımlık kodla bu telefona özel anahtar alınır.
async function pair(){if(!code)return;const name=/iPhone/.test(navigator.userAgent)?'iPhone':/iPad/.test(navigator.userAgent)?'iPad':/Android/.test(navigator.userAgent)?'Android telefon':'Tarayıcı';
try{const r=await fetch('/api/pair',{method:'POST',headers:{'X-Aria-Token':t,'Content-Type':'application/json'},body:JSON.stringify({code,name})});
if(r.ok){t=(await r.json()).token;localStorage.setItem('dt',t)}}catch(e){}}
const ready=pair();
const $=id=>document.getElementById(id);
async function api(path,body){await ready;const r=await fetch(path,{method:body?'POST':'GET',headers:{'X-Aria-Token':t,'Content-Type':'application/json'},body:body?JSON.stringify(body):undefined});
if(r.status==401)throw new Error('Yetkisiz. Bilgisayardaki QR kodu yeniden okut.');
if(r.status==403)throw new Error('Bilgisayarda izin verilmedi (Aria > Ayarlar > Telefon).');
if(!r.ok)throw new Error('Hata '+r.status);return r.json()}
function add(c,x){const d=document.createElement('div');d.className='b '+c;d.textContent=x;$('log').appendChild(d);$('log').scrollTop=1e9;return d}
api('/api/status').then(j=>{$('st').textContent='● bağlı';add('ai','Merhaba, ben Aria. '+(j.status||''))}).catch(e=>{$('st').textContent='● bağlı değil';add('ai',e.message)});
$('f').onsubmit=async e=>{e.preventDefault();const v=$('q').value.trim();if(!v)return;$('q').value='';add('me',v);const w=add('ai','…');
try{const j=await api('/api/ask',{text:v});w.textContent=j.reply||'(cevap yok)'}catch(x){w.textContent=x.message}};
document.querySelectorAll('[data-c]').forEach(b=>b.onclick=async()=>{try{const j=await api('/api/cmd',{cmd:b.dataset.c});add('ai',j.result||'Tamam.')}catch(x){add('ai',x.message)}});

let page='chat',abort=null,statsTimer=0;
document.querySelectorAll('#tabs button').forEach(b=>b.onclick=()=>{page=b.dataset.p;
document.querySelectorAll('#tabs button').forEach(x=>x.classList.toggle('on',x==b));
['chat','scr','sys'].forEach(id=>$(id).hidden=id!=page);
watch();clearTimeout(statsTimer);if(page=='sys')stats()});
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
function watch(){if(abort){abort.abort();abort=null}
if(page=='scr'&&!document.hidden){abort=new AbortController();stream(abort.signal)}}
document.addEventListener('visibilitychange',watch);
function show(jpg){const u=URL.createObjectURL(new Blob([jpg],{type:'image/jpeg'}));const o=$('img').src;$('img').src=u;if(o.startsWith('blob:'))URL.revokeObjectURL(o)}
async function stream(sig){await ready;while(!sig.aborted){let wait=1000;
try{const r=await fetch('/api/stream?q=55&w=1000&fps=8',{headers:{'X-Aria-Token':t},signal:sig});
if(r.status==401){$('scrst').textContent='Yetkisiz. Bilgisayardaki QR kodu yeniden okut.';return}
if(r.status==403){$('scrst').textContent='Bilgisayarda izin verilmedi (Aria > Ayarlar > Telefon).';wait=3000}
else if(r.ok){const rd=r.body.getReader();let buf=new Uint8Array(0);
for(;;){const{value,done}=await rd.read();if(done)break;
const n=new Uint8Array(buf.length+value.length);n.set(buf);n.set(value,buf.length);buf=n;
let at=0,last=null;while(buf.length-at>=4){const len=new DataView(buf.buffer,at,4).getUint32(0);if(buf.length-at-4<len)break;if(len)last=buf.slice(at+4,at+4+len);at+=4+len}
if(at)buf=buf.slice(at);if(last)show(last);$('scrst').textContent='● canlı'}
$('scrst').textContent='Yayın durdu, yeniden bağlanıyor…'}
else wait=3000}
catch(e){if(sig.aborted)return;$('scrst').textContent='bağlantı yok'}
await sleep(wait)}}
// Girdiler sırayla gider; beklerken biriken fare hareketi tek isteğe toplanır (saniyede en çok 20).
let ax=0,ay=0,wh=0,queue=[],busy=false;
function collect(){const dx=Math.round(ax),dy=Math.round(ay),d=Math.round(wh);
if(dx||dy){ax-=dx;ay-=dy;queue.push({t:'move',dx,dy})}if(d){wh-=d;queue.push({t:'wheel',d})}}
function send(o){collect();queue.push(o);pump()}
async function pump(){if(busy)return;busy=true;
try{for(;;){if(!queue.length)collect();if(!queue.length)break;const t0=Date.now();await api('/api/input',queue.shift());await sleep(Math.max(0,50-(Date.now()-t0)))}}
catch(e){queue=[];ax=ay=wh=0;$('scrst').textContent=e.message}busy=false}
let last=null,moved=false,t0=0;const img=$('img');
img.addEventListener('touchstart',e=>{e.preventDefault();const q=e.touches[0];last={x:q.clientX,y:q.clientY};moved=false;t0=Date.now()},{passive:false});
img.addEventListener('touchmove',e=>{e.preventDefault();const q=e.touches[0];const dx=q.clientX-last.x,dy=q.clientY-last.y;last={x:q.clientX,y:q.clientY};if(Math.abs(dx)+Math.abs(dy)>1)moved=true;
if(e.touches.length>=2)wh+=-dy*8;else{ax+=dx*1.8;ay+=dy*1.8}pump()},{passive:false});
img.addEventListener('touchend',e=>{e.preventDefault();if(!moved&&Date.now()-t0<300)send({t:'click',b:'left'})},{passive:false});
document.querySelectorAll('[data-r]').forEach(b=>b.onclick=()=>send({t:'click',b:b.dataset.r}));
document.querySelectorAll('[data-w]').forEach(b=>b.onclick=()=>send({t:'wheel',d:+b.dataset.w}));
document.querySelectorAll('[data-k]').forEach(b=>b.onclick=()=>send({t:'key',k:b.dataset.k}));
document.querySelectorAll('[data-m]').forEach(b=>b.onclick=()=>send({t:'media',a:b.dataset.m}));
$('tf').onsubmit=e=>{e.preventDefault();const v=$('tt').value;if(!v)return;$('tt').value='';send({t:'text',s:v})};

async function stats(){if(page!='sys')return;
try{const j=await api('/api/stats');const c=(a,b)=>'<div class="c"><span>'+a+'</span><b>'+b+'</b></div>';
$('stats').innerHTML=c('CPU','%'+j.cpu)+c('RAM','%'+j.ram+' ('+j.ramUsedGb+'/'+j.ramTotalGb+' GB)')+c('Disk','%'+j.disk)+c('GPU','%'+j.gpu)+
c('CPU sıcaklığı',j.cpuTemp==null?'—':Math.round(j.cpuTemp)+'°C')+c('GPU sıcaklığı',j.gpuTemp==null?'—':Math.round(j.gpuTemp)+'°C')+c('Çalışma süresi',j.uptime)+c('Dinleme',j.listening?'Aktif':'Kapalı')}
catch(e){$('stats').textContent=e.message}clearTimeout(statsTimer);statsTimer=setTimeout(stats,2000)}
</script></body></html>
""";
}
