using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Aria;

int failed = 0, passed = 0;
void Check(string name, bool ok) { if (ok) passed++; else failed++; Console.WriteLine((ok ? "GECTI  " : "KALDI  ") + name); }

var calls = new List<string>();
var sessions = new RemoteSessions();
bool screenOn = false, controlOn = false, userSaysYes = true;
int prompts = 0, frame = 0;
bool Switch(RemoteNeed n) => n == RemoteNeed.Screen ? screenOn : n == RemoteNeed.Control && controlOn;
Task<bool> Auth(RemoteNeed n, string c)
{
    if (!Switch(n)) return Task.FromResult(false);
    if (sessions.IsApproved(c, n)) return Task.FromResult(true);
    if (sessions.IsDenied(c, n)) return Task.FromResult(false);
    prompts++;
    if (userSaysYes) sessions.Approve(c, n); else sessions.Deny(c, n);
    return Task.FromResult(userSaysYes);
}
var server = new RemoteServer
{
    Authorize = Auth,
    StillAllowed = (n, c) => Switch(n) && sessions.IsApproved(c, n),
    Screen = (q, w) => BitConverter.GetBytes(frame++ / 2), // her goruntu iki kez ayni gelir
    Input = b => { calls.Add("input"); return Task.FromResult("ok"); },
    Command = (cmd, c) => { calls.Add("cmd:" + cmd); return Task.FromResult("ok"); },
    Apps = () => { calls.Add("apps"); return Task.FromResult("[]"); },
    Windows = () => { calls.Add("windows"); return "[]"; },
    OpenApp = (n, c) => { calls.Add("open"); return Task.FromResult("ok"); },
    Routines = () => { calls.Add("routines"); return "[]"; },
    RunRoutine = (n, c) => { calls.Add("routine"); return Task.FromResult("ok"); },
};
var cert = RemoteCert.Load(RemoteCert.CreatePfx(new[] { System.Net.IPAddress.Loopback }));
server.Certificate = cert;
var phone = server.Devices.Pair(server.Devices.PairingCode(), "Test telefonu")!.Value;
var good = phone.token;
server.Start(18765);
// Test istemcisi yalnızca bu sertifikayı kabul eder.
var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, c, _, _) => c != null && c.Thumbprint == cert.Thumbprint };
var http = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{server.Port}") };
bool plain;
try { using var p = new HttpClient(); using var r = await p.GetAsync($"http://127.0.0.1:{server.Port}/"); plain = r.IsSuccessStatusCode; }
catch (HttpRequestException) { plain = false; }
Check("şifresiz HTTP cevap almaz", !plain);

async Task<int> Call(string path, string? json = null, string? token = null)
{
    var m = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, path);
    m.Headers.Add("X-Aria-Token", token ?? good);
    if (json != null) m.Content = new StringContent(json, Encoding.UTF8, "application/json");
    using var r = await http.SendAsync(m);
    return (int)r.StatusCode;
}

// 1) Izinler kapaliyken hicbir islem calismamali
var blocked = new (string, string?)[] {
    ("/api/open", "{\"name\":\"C:\\\\x.exe\"}"), ("/api/routine", "{\"name\":\"a\"}"), ("/api/routines", null), ("/api/apps", null),
    ("/api/windows", null), ("/api/input", "{}"), ("/api/screen", null), ("/api/stream", null),
    ("/api/cmd", "{\"cmd\":\"plugin_start:Marx\"}"), ("/api/cmd", "{\"cmd\":\"game_on\"}") };
foreach (var (p, b) in blocked) Check($"izin kapali -> 403: {p} {b}", await Call(p, b) == 403);
Check("reddedilen isteklerde hicbir islem calismadi", calls.Count == 0);
Check("izin kapaliyken onay penceresi acilmadi", prompts == 0);
Check("medya tusu izinsiz calisir (eski davranis)", await Call("/api/cmd", "{\"cmd\":\"volume_up\"}") == 200);

// 2) Ekran izni kontrol yetkisi vermemeli
screenOn = true;
Check("ekran izni ekrani acar", await Call("/api/screen") == 200);
Check("ekran izni program actirmaz", await Call("/api/open", "{\"name\":\"a\"}") == 403);
controlOn = true; screenOn = false; sessions = new RemoteSessions();
Check("kontrol izni program acar", await Call("/api/open", "{\"name\":\"a\"}") == 200);
Check("kontrol izni ekran gostermez", await Call("/api/screen") == 403 && await Call("/api/stream") == 403);
controlOn = false; screenOn = true; calls.Clear();

// 3) Arac tablosu
foreach (var t in new[] { "delete_file", "close_app", "type_text", "get_clipboard", "set_clipboard", "clipboard_history", "read_aloud", "meeting_recording", "bilinmeyen_arac" })
    Check("telefondan asla: " + t, RemotePolicy.ForTool(t) == RemoteNeed.Never);
foreach (var t in new[] { "open_app", "open_path", "run_plugin", "game_mode", "save_routine", "remember", "find_files" })
    Check("kontrol izni ister: " + t, RemotePolicy.ForTool(t) == RemoteNeed.Control);
Check("look_at_screen ekran izni ister", RemotePolicy.ForTool("look_at_screen") == RemoteNeed.Screen);

// 4) Acilabilir dosya turleri
var tmp = Directory.CreateTempSubdirectory().FullName;
foreach (var (n, safe) in new[] { ("a.txt", true), ("a.pdf", true), ("a.exe", false), ("a.bat", false), ("a.lnk", false), ("a.ps1", false), ("uzantisiz", false) })
{
    var p = Path.Combine(tmp, n); File.WriteAllText(p, "");
    Check($"guvenli dosya mi {n} = {safe}", RemotePolicy.IsSafeToOpen(p) == safe);
}
Check("olmayan yol guvenli sayilmaz", !RemotePolicy.IsSafeToOpen("C:\\yok\\x.txt") && !RemotePolicy.IsSafeToOpen("calc"));

// 5) Canli yayin
async Task<(int frames, int alive, bool closed)> Watch(int ms, Action? middle = null)
{
    var m = new HttpRequestMessage(HttpMethod.Get, "/api/stream?fps=10");
    m.Headers.Add("X-Aria-Token", good);
    using var r = await http.SendAsync(m, HttpCompletionOption.ResponseHeadersRead);
    using var s = await r.Content.ReadAsStreamAsync();
    int frames = 0, alive = 0; bool did = false;
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var head = new byte[4];
    while (sw.ElapsedMilliseconds < ms)
    {
        if (!did && sw.ElapsedMilliseconds > ms / 3) { did = true; middle?.Invoke(); }
        if (await s.ReadAtLeastAsync(head, 4, false) < 4) return (frames, alive, true);
        int len = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head);
        if (len == 0) { alive++; continue; }
        await s.ReadExactlyAsync(new byte[len]); frames++;
    }
    return (frames, alive, false);
}
var live = await Watch(12000);
Console.WriteLine($"       12 sn: {live.frames} degisen kare");
Check("yayin 10 sn sinirini takilmadan gecer", !live.closed && live.frames >= 45);
Check("ayni goruntu tekrar gonderilmez", live.frames <= 65);
var cut = await Watch(6000, () => sessions.RevokeAll());
Check("'Kes' yayini hemen kapatir", cut.closed);
prompts = 0;
Check("kesildikten sonra yeni onay penceresi acilmaz", await Call("/api/stream") == 403 && prompts == 0);
sessions = new RemoteSessions();
var off = await Call("/api/screen") == 200;
var sw2 = await Watch(6000, () => screenOn = false);
Check("ekran izni kapatilinca yayin durur", off && sw2.closed);

// 6) Onay: hayir denince pencere tekrar tekrar acilmaz; onay cihaza ozel
sessions = new RemoteSessions(); screenOn = true; userSaysYes = false; prompts = 0;
for (int i = 0; i < 5; i++) await Call("/api/screen");
Check("'Hayir' sonrasi tek pencere", prompts == 1);
var clock = DateTime.Now;
var s2 = new RemoteSessions(() => clock);
s2.Approve("10.0.0.2", RemoteNeed.Screen);
Check("onay baska cihaza gecmez", s2.IsApproved("10.0.0.2", RemoteNeed.Screen) && !s2.IsApproved("10.0.0.3", RemoteNeed.Screen));
Check("ekran onayi kontrol vermez", !s2.IsApproved("10.0.0.2", RemoteNeed.Control));
s2.Approve("10.0.0.4", RemoteNeed.Control);
Check("kontrol onayi ekran vermez", !s2.IsApproved("10.0.0.4", RemoteNeed.Screen));
clock = clock.AddMinutes(31);
Check("onay 30 dakikada biter", !s2.IsApproved("10.0.0.2", RemoteNeed.Screen) && !s2.IsApproved("10.0.0.4", RemoteNeed.Control));
s2.Approve("10.0.0.2", RemoteNeed.Screen); s2.Approve("10.0.0.4", RemoteNeed.Control); s2.RevokeAll();
Check("Kes butun izinleri iptal eder", !s2.IsApproved("10.0.0.2", RemoteNeed.Screen) && !s2.IsApproved("10.0.0.4", RemoteNeed.Control));

// 7) Girdi hizi ve anahtar denemesi
controlOn = true; userSaysYes = true; sessions = new RemoteSessions();
int ok = 0; for (int i = 0; i < 200; i++) if (await Call("/api/input", "{}") == 200) ok++;
Check("200 ardisik girdi reddedilmiyor", ok == 200);
Check("adres satirindaki anahtar kabul edilmez", await Call($"/api/status?t={good}", null, "") == 401);
// Eşleştirme ve cihaz bazında iptal
async Task<(int code, string token)> Pairing(string code, string name)
{
    using var r = await http.PostAsync("/api/pair", new StringContent(System.Text.Json.JsonSerializer.Serialize(new { code, name }), Encoding.UTF8, "application/json"));
    var body = await r.Content.ReadAsStringAsync();
    return ((int)r.StatusCode, r.IsSuccessStatusCode ? System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("token").GetString()! : "");
}
var code = server.Devices.PairingCode();
var second = await Pairing(code, "İkinci telefon");
Check("QR koduyla eşleşme", second.code == 200 && second.token.Length == 64 && second.token != good);
Check("aynı kod ikinci kez çalışmaz", (await Pairing(code, "x")).code == 401);
Check("uydurma kod çalışmaz", (await Pairing("0000", "x")).code == 401);
screenOn = true; userSaysYes = true; sessions = new RemoteSessions();
Check("ilk telefon ekranı açar", await Call("/api/screen") == 200);
prompts = 0;
Check("ikinci telefon ayrıca onay ister", await Call("/api/screen", null, second.token) == 200 && prompts == 1);
server.Devices.Remove(phone.device.Id);
Check("kaldırılan telefon reddedilir", await Call("/api/status") == 401);
Check("diğer telefon etkilenmez", await Call("/api/status", null, second.token) == 200);
var devFile = Path.Combine(tmp, "devices.json");
var store = new RemoteDevices(devFile);
var saved = store.Pair(store.PairingCode(), "Kalıcı\n<b>")!.Value;
Check("cihaz listesi kalıcı, anahtar düz saklanmıyor", new RemoteDevices(devFile).Authenticate(saved.token)?.Id == saved.device.Id && !File.ReadAllText(devFile).Contains(saved.token));
var when = DateTime.UtcNow;
var timed = new RemoteDevices(null, () => when);
var old = timed.PairingCode(); when = when.AddMinutes(11);
Check("eşleştirme kodu 10 dakikada biter", timed.Pair(old, "x") is null);
var full = new RemoteDevices();
for (int i = 0; i < RemoteDevices.Max; i++) full.Pair(full.PairingCode(), "t");
Check("en fazla 10 telefon", full.Pair(full.PairingCode(), "t") is null);
File.WriteAllText(devFile, "{bozuk");
Check("bozuk liste hiçbir telefonu kabul etmez", new RemoteDevices(devFile).Authenticate(saved.token) is null);

for (int i = 0; i < 10; i++) await Call("/api/status", null, "yanlis");
Check("10 hatali denemeden sonra kilit", await Call("/api/status", null, "yanlis") == 429);
server.Stop();

// 8) Guncelleme imzasi
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
var data = RandomNumberGenerator.GetBytes(5000);
var sig = key.SignData(UpdateVerify.Message("0.6.0", new MemoryStream(data)), HashAlgorithmName.SHA256);
bool V(string k, string v, byte[] d, byte[] s) => UpdateVerify.Verify(k, v, new MemoryStream(d), s);
Check("dogru imza kabul", V(pub, "0.6.0", data, sig));
var bad = (byte[])data.Clone(); bad[10] ^= 1;
Check("degistirilmis dosya red", !V(pub, "0.6.0", bad, sig));
Check("baska surum numarasi red", !V(pub, "0.7.0", data, sig));
using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
Check("baska anahtar red", !V(Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()), "0.6.0", data, sig));
Check("anahtar ayarlanmamissa red", !V("", "0.6.0", data, sig));
Check("bozuk imza red", !V(pub, "0.6.0", data, new byte[] { 1, 2, 3 }));

Check("sayfa anahtarı # sonrasından okur", RemotePage.Html.Contains("location.hash.slice(1)).get('p')") && !RemotePage.Html.Contains("location.search"));

// 9) İşlemi yapan katman (Tools.cs)
int confirms = 0, plug = 0, game = 0, meet = 0;
var runner = new ToolRunner(new ToolHost
{
    Confirm = _ => { confirms++; return Task.FromResult(false); },
    Plugin = (_, _) => { plug++; return "calisti"; },
    SetGameMode = _ => game++,
    Meeting = _ => { meet++; return Task.FromResult(""); }
});
System.Text.Json.JsonElement J(object o) => System.Text.Json.JsonSerializer.SerializeToElement(o);
foreach (var t in new[] { "open_app", "run_plugin", "stop_plugin", "game_mode", "open_path", "find_files", "save_routine", "remember", "look_at_screen" })
    Check("izinsiz telefon aracı: " + t, (await runner.CallAsync(t, J(new { name = "x", path = "x" }), _ => Task.FromResult(false))).Contains("izin verilmedi"));
Check("izinsiz çağrılar iş yapmadı", plug == 0 && game == 0);
Func<RemoteNeed, Task<bool>> yes = _ => Task.FromResult(true);
Check("toplantı kaydı telefondan yok", (await runner.CallAsync("meeting_recording", J(new { action = "start" }), yes)).Contains("telefondan yap") && meet == 0);
var exe = Path.Combine(tmp, "t.exe"); File.WriteAllText(exe, "");
Check("izinli telefon bile exe açamaz", (await runner.CallAsync("open_path", J(new { path = exe }), yes)).Contains("telefondan açılamaz"));
Check("yerelde exe onay ister", (await runner.CallAsync("open_path", J(new { path = exe }))).Contains("onaylamadı") && confirms == 1);
Check("izinli eklenti çalışır", await runner.CallAsync("run_plugin", J(new { name = "m" }), yes) == "calisti" && plug == 1);

System.Net.IPAddress A(string s) => System.Net.IPAddress.Parse(s);
bool Peer(string r, string l, bool ts) => RemoteServer.IsAllowedPeer(A(r), A(l), _ => ts);
Check("ev ağı kabul", Peer("192.168.1.20", "192.168.1.5", false));
Check("Tailscale kabul", Peer("100.90.1.2", "100.80.3.4", true));
Check("operatör ağındaki 100.x, Tailscale değilse red", !Peer("100.90.1.2", "100.80.3.4", false));
Check("100.x kaynağı ev arayüzüne gelirse red", !Peer("100.90.1.2", "192.168.1.5", true));
Check("internetten gelen red", !Peer("8.8.8.8", "100.80.3.4", true));

{
    int ran = 0;
    var limited = new ToolRunner(new ToolHost { Can = t => Aria.Server.Caps.ForTool(t) == "ai_chat", Plugin = (_, _) => { ran++; return ""; } });
    var toolArgs = System.Text.Json.JsonSerializer.SerializeToElement(new { name = "m" });
    Check("izinsiz üye aracı çalıştıramaz", (await limited.CallAsync("run_plugin", toolArgs)).Contains("izni yok") && ran == 0);
    Check("bilinmeyen araç en yüksek yetkiyi ister", Aria.Server.Caps.ForTool("yeni_arac") == "system_advanced");
}

await ServerTests.Run(Check);

Console.WriteLine($"\n{passed} gecti, {failed} kaldi");
return failed == 0 ? 0 : 1;
