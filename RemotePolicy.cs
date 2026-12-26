using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aria;

/// <summary>Telefondan gelen bir işlem için gereken izin.</summary>
public enum RemoteNeed
{
    /// <summary>Gizli anahtar yeterli.</summary>
    None,
    /// <summary>"Ekranı görüntülemeye izin ver" + bilgisayardaki onay.</summary>
    Screen,
    /// <summary>"Kontrole izin ver" + bilgisayardaki onay.</summary>
    Control,
    /// <summary>Telefondan hiçbir zaman yapılamaz.</summary>
    Never
}

/// <summary>Telefon yetkilerinin tek kaynağı. Listede olmayan her şey reddedilir.</summary>
public static class RemotePolicy
{
    static readonly HashSet<string> Free = new()
    {
        "media_control", "set_volume", "search_web", "add_reminder", "list_reminders", "cancel_reminder",
        "list_memory", "list_routines", "log_day", "get_journal", "search_history", "set_persona",
        "list_watches", "daily_briefing", "system_info"
    };
    static readonly HashSet<string> NeedScreen = new() { "look_at_screen", "list_open_windows" };
    static readonly HashSet<string> NeedControl = new()
    {
        "open_app", "open_url", "open_path", "run_plugin", "stop_plugin", "list_plugins", "list_installed_apps",
        "list_desktop_items", "find_files", "big_files", "game_mode", "get_action_log",
        // Kalıcı olarak saklanıp sonradan bilgisayarda etkili olanlar
        "remember", "forget", "save_routine", "delete_routine", "set_translate_mode", "add_watch", "remove_watch"
    };

    public static RemoteNeed ForTool(string name) =>
        Free.Contains(name) ? RemoteNeed.None :
        NeedScreen.Contains(name) ? RemoteNeed.Screen :
        NeedControl.Contains(name) ? RemoteNeed.Control : RemoteNeed.Never;

    public static RemoteNeed ForCommand(string cmd) => cmd switch
    {
        "play_pause" or "next" or "previous" or "mute" or "volume_up" or "volume_down" or "lock" => RemoteNeed.None,
        _ => RemoteNeed.Control // oyun modu ve eklentiler program çalıştırır
    };

    // Açılınca kod çalıştırmayan türler. Bunların dışındaki her dosya "program" sayılır.
    static readonly string[] Documents =
    {
        ".txt", ".log", ".md", ".pdf", ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".mp3", ".wav", ".flac", ".m4a",
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".csv"
    };

    public static bool IsSafeToOpen(string path)
    {
        if (Directory.Exists(path)) return true;
        // Windows sondaki nokta ve boşlukları yok sayar: "a.exe." yine a.exe'dir.
        var p = path.TrimEnd('.', ' ');
        return File.Exists(path) && Documents.Contains(Path.GetExtension(p).ToLowerInvariant());
    }
}

/// <summary>Bilgisayarda verilen onaylar. Her telefon (IP) ve her izin türü ayrıdır.</summary>
public sealed class RemoteSessions
{
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    readonly Dictionary<(string, RemoteNeed), DateTime> _ok = new(), _no = new();
    readonly Func<DateTime> _now;
    DateTime _blockedUntil;

    public RemoteSessions(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.Now);

    public bool IsApproved(string client, RemoteNeed need) { lock (_ok) return _ok.TryGetValue((client, need), out var until) && _now() < until; }
    public bool IsDenied(string client, RemoteNeed need) { lock (_ok) return _now() < _blockedUntil || (_no.TryGetValue((client, need), out var until) && _now() < until); }
    public void Approve(string client, RemoteNeed need) { lock (_ok) { _ok[(client, need)] = _now() + Length; _no.Remove((client, need)); } }
    public void Deny(string client, RemoteNeed need) { lock (_ok) { _ok.Remove((client, need)); _no[(client, need)] = _now() + Cooldown; } }

    /// <summary>Bütün onayları siler; bir süre hiçbir telefon yeni onay penceresi açtıramaz.</summary>
    public void RevokeAll() { lock (_ok) { _ok.Clear(); _blockedUntil = _now() + Cooldown; } }
}
