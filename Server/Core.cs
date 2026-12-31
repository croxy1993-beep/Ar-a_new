using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aria.Server;

public static class AriaIds
{
    public const string ClientId = "1586411224713928756";
    public const string GuildId = "1551586915352969317";
    public const string Invite = "https://discord.gg/AQSBrfxRr";
    // İki ana yönetici bilerek koda sabitlendi: hiçbir komut ya da ayar dosyası yenisini ekleyemez.
    public static readonly IReadOnlySet<string> Owners = new HashSet<string> { "1020761559141711882", "996042982291673130" };
    public const int Port = 47831;
    public static string RedirectUri(int port) => $"http://127.0.0.1:{port}/auth/callback";
}

/// <summary>Kimlik "access", ARIA'ya giriş hakkıdır; diğerleri tek tek özelliklerdir.</summary>
public static class Caps
{
    public const string Access = "access";
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["pc_control"] = "Bilgisayar kontrolü", ["phone"] = "Telefon bağlantısı", ["screen_view"] = "Ekran görüntüleme",
        ["screen_live"] = "Canlı ekran", ["voice"] = "Sesli asistan", ["ai_chat"] = "Yapay zekâ sohbeti",
        ["app_open"] = "Uygulama açma", ["game_open"] = "Oyun açma", ["files"] = "Dosya yönetimi",
        ["system_advanced"] = "Gelişmiş sistem", ["special"] = "Özel ARIA özellikleri"
    };

    /// <summary>Bir aracı çalıştırmak için gereken özellik. Bilinmeyen araç en yüksek yetkiyi ister.</summary>
    public static string ForTool(string tool) => tool switch
    {
        "open_app" or "open_url" or "list_installed_apps" => "app_open",
        "game_mode" or "run_plugin" or "stop_plugin" or "list_plugins" => "game_open",
        "open_path" or "find_files" or "big_files" or "delete_file" or "list_desktop_items" => "files",
        "look_at_screen" or "list_open_windows" => "screen_view",
        "close_app" or "type_text" or "media_control" or "set_volume" or "get_clipboard" or "set_clipboard" or "clipboard_history" => "pc_control",
        "meeting_recording" or "read_aloud" => "voice",
        "search_web" or "add_reminder" or "list_reminders" or "cancel_reminder" or "remember" or "forget" or "list_memory" or "set_persona"
            or "set_translate_mode" or "log_day" or "get_journal" or "search_history" or "daily_briefing" or "list_routines" or "list_watches" => "ai_chat",
        _ => "system_advanced"
    };
}

public sealed record Grant(string Subject, bool IsRole, string Cap, DateTime? Until, string By, DateTime At);
public sealed record Block(string UserId, DateTime? Until, string Reason, string By);
public sealed record Warning(string UserId, string Reason, string By, DateTime At);
public sealed record Audit(DateTime At, string Actor, string Action, string Target, string Detail);
public sealed record Session(string Hash, string UserId, string Name, DateTime Expires);
public sealed record Ticket(int Number, string ChannelId, string UserId, string Kind, bool Open, DateTime At);
public sealed record Helper(string Id, bool IsRole);

public sealed class Data
{
    public List<Grant> Grants { get; set; } = new();
    public List<Block> Blocks { get; set; } = new();
    public List<Warning> Warnings { get; set; } = new();
    public List<Audit> Audits { get; set; } = new();
    public List<Session> Sessions { get; set; } = new();
    public List<Ticket> Tickets { get; set; } = new();
    public List<Profile> Profiles { get; set; } = new();
    /// <summary>Ticket'larda etiketlenecek ek destekçiler (iki yönetici her zaman dahildir).</summary>
    public List<Helper> Staff { get; set; } = new();
}

/// <summary>Tek dosyalık JSON veritabanı. Bozuk dosyanın üzerine asla yazılmaz.</summary>
public sealed class Database
{
    readonly string _file;
    readonly object _lock = new();
    readonly Data _d;

    public Database(string file)
    {
        _file = file;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!File.Exists(file)) { _d = new Data(); return; }
        try { _d = JsonSerializer.Deserialize<Data>(File.ReadAllText(file)) ?? throw new JsonException("boş"); }
        catch (JsonException ex) { throw new InvalidDataException($"Veritabanı okunamadı: {file}. Yedeği (.bak) geri koy. {ex.Message}"); }
    }

    public T Read<T>(Func<Data, T> f) { lock (_lock) return f(_d); }

    public void Write(Action<Data> f)
    {
        lock (_lock)
        {
            f(_d);
            if (_d.Audits.Count > 5000) _d.Audits.RemoveRange(0, _d.Audits.Count - 5000);
            _d.Sessions.RemoveAll(s => s.Expires < DateTime.UtcNow);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_d));
            if (File.Exists(_file)) File.Replace(tmp, _file, _file + ".bak"); else File.Move(tmp, _file);
        }
    }

    public void Log(string actor, string action, string target, string detail = "")
        => Write(d => d.Audits.Add(new Audit(DateTime.UtcNow, actor, action, target, detail)));
}

public sealed record Verdict(bool Allowed, bool Owner, string[] Caps, string Reason);

/// <summary>Yetki kararının tek yeri.</summary>
public sealed class Access
{
    readonly Database _db;
    public Access(Database db) => _db = db;
    static bool Live(DateTime? until) => until is null || until > DateTime.UtcNow;

    public Verdict Evaluate(string userId, IReadOnlyCollection<string>? roles, bool isMember)
    {
        bool owner = AriaIds.Owners.Contains(userId);
        if (!isMember) return new(false, owner, Array.Empty<string>(), "Discord sunucusunun üyesi değilsin.");
        if (owner) return new(true, true, Aria.Server.Caps.All.Keys.ToArray(), "");
        return _db.Read(d =>
        {
            if (d.Blocks.Any(b => b.UserId == userId && Live(b.Until)))
                return new Verdict(false, false, Array.Empty<string>(), "ARIA erişimin kısıtlandı.");
            var mine = d.Grants.Where(g => Live(g.Until) && (g.IsRole ? roles?.Contains(g.Subject) == true : g.Subject == userId))
                .Select(g => g.Cap).ToHashSet();
            return mine.Contains(Aria.Server.Caps.Access)
                ? new Verdict(true, false, mine.Where(Aria.Server.Caps.All.ContainsKey).ToArray(), "")
                : new Verdict(false, false, Array.Empty<string>(), "Bu hesaba ARIA erişimi verilmemiş.");
        });
    }
}

/// <summary>Gizli bilgiler: önce ortam değişkeni, yoksa Windows'ta DPAPI ile şifrelenmiş dosya.</summary>
public sealed class Secrets
{
    public string BotToken { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public bool Complete => BotToken.Length > 0 && ClientSecret.Length > 0;

    public static Secrets Load(string file, Func<byte[], byte[]> unprotect)
    {
        var s = new Secrets();
        try { if (File.Exists(file)) s = JsonSerializer.Deserialize<Secrets>(unprotect(File.ReadAllBytes(file))) ?? s; }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { }
        var t = Environment.GetEnvironmentVariable("ARIA_DISCORD_BOT_TOKEN");
        var c = Environment.GetEnvironmentVariable("ARIA_DISCORD_CLIENT_SECRET");
        if (!string.IsNullOrWhiteSpace(t)) s.BotToken = t.Trim();
        if (!string.IsNullOrWhiteSpace(c)) s.ClientSecret = c.Trim();
        return s;
    }

    public void Save(string file, Func<byte[], byte[]> protect)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, protect(JsonSerializer.SerializeToUtf8Bytes(this)));
    }
}

public static class Keys
{
    public static string New() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    public static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
