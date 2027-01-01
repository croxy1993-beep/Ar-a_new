using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Aria.Server;

public sealed class Profile
{
    public string UserId { get; set; } = "";
    public string Bio { get; set; } = "";
    public string Title { get; set; } = "";
    public string Banner { get; set; } = "";
    public int Color { get; set; } = 0x8B5CF6;
    public int Messages { get; set; }
    /// <summary>XP getiren mesajlar: kişi başı dakikada en fazla bir.</summary>
    public int XpMessages { get; set; }
    public long VoiceSeconds { get; set; }
    public int GamePoints { get; set; }
    public int GameWins { get; set; }
    public string GameDay { get; set; } = "";
    public int GameToday { get; set; }
    public DateTime LastXp { get; set; }

    public long Xp => XpMessages * 15L + VoiceSeconds / 60 * 5 + GamePoints;
    /// <summary>n. seviyeye toplam 100·n² XP ile ulaşılır.</summary>
    public int Level => (int)Math.Floor(Math.Sqrt(Xp / 100.0));
}

public sealed record Command(string Name, string Usage, string Text, string Category, bool Admin = false);

/// <summary>.help menüsü, kişisel profil ve istatistikler. Yalnızca burada listelenen komutlar yardımda görünür.</summary>
public sealed class Profiles
{
    public static readonly (string Key, string Title, bool Admin)[] Categories =
    {
        ("oyun", "Eğlence ve mini oyunlar", false), ("profil", "Profil ve kişiselleştirme", false), ("seviye", "Seviye, XP ve başarımlar", false),
        ("ai", "Yapay zekâ", false), ("ticket", "Ticket ve destek", false), ("sunucu", "Sunucu araçları", false),
        ("mod", "Moderasyon", true)
    };

    public static readonly Command[] Commands =
    {
        new(".oyunlar", ".oyunlar", "Bütün oyunların listesi.", "oyun"),
        new(".bilgi", ".bilgi", "5 soruluk bilgi yarışması (düğmeyle).", "oyun"),
        new(".dogruyanlis", ".dogruyanlis", "Doğru mu yanlış mı?", "oyun"),
        new(".matematik", ".matematik", "Matematik yarışı, ilk doğru yazan alır.", "oyun"),
        new(".emoji", ".emoji", "Emojilerden kelimeyi bul.", "oyun"),
        new(".film", ".film", "Emojilerden film ya da dizi bul.", "oyun"),
        new(".sarki", ".sarki", "Emoji ve sanatçı ipucundan şarkıyı bul.", "oyun"),
        new(".zincir", ".zincir", "Kelime zinciri: son harfle devam et.", "oyun"),
        new(".hafiza", ".hafiza", "Meyve sırasını aklında tut ve tekrarla.", "oyun"),
        new(".refleks", ".refleks", "Düğme yeşil olunca ilk basan kazanır.", "oyun"),
        new(".tkm", ".tkm  •  .tkm @kişi", "Taş, kâğıt, makas (bota ya da arkadaşa karşı).", "oyun"),
        new(".duello", ".duello @kişi", "İki kişilik bilgi düellosu.", "oyun"),
        new(".takimyarisi", ".takimyarisi", "Katıl düğmesiyle takım yarışması.", "oyun"),
        new(".sesoyunu", ".sesoyunu", "Ses kanalında yasaklı kelimeyle anlatma oyunu.", "oyun"),
        new(".takimkur", ".takimkur", "Ses kanalındakileri iki takıma böler.", "oyun"),
        new(".neoynasak", ".neoynasak Valorant, CS2", "Ne oynayacağınızı seçer.", "oyun"),
        new(".skor", ".skor", "Oyun puanı sıralaması.", "oyun"),
        new(".bitir", ".bitir", "Bu kanaldaki oyunu bitirir (başlatan ya da yönetici).", "oyun"),
        new(".profil", ".profil [@kişi]", "Profil kartını gösterir.", "profil"),
        new(".profilduzenle", ".profilduzenle", "Düğmelerle profilini düzenle.", "profil"),
        new(".biyografi", ".biyografi Merhaba, ben...", "Biyografini yazar (en çok 200 karakter). `.biyografi sil`", "profil"),
        new(".baslik", ".baslik Gece Kuşu", "Özel unvanın (en çok 32 karakter). `.baslik sil`", "profil"),
        new(".renk", ".renk mor  •  .renk #ff8800", "Profil kartının rengi.", "profil"),
        new(".banner", ".banner https://.../resim.png", "Profil bannerı (https resim bağlantısı). `.banner sil`", "profil"),
        new(".istatistik", ".istatistik [@kişi]", "Mesaj ve ses istatistikleri.", "seviye"),
        new(".rank", ".rank  •  .rank ses", "Sunucu sıralaması (XP ya da ses süresi).", "seviye"),
        new(".rozetler", ".rozetler [@kişi]", "Kazanılan ve kazanılacak rozetler.", "seviye"),
        new("@ARIA", "@ARIA bugün ne pişirsem?", "Beni etiketleyip soru sor (saatte 10 soru).", "ai"),
        new("Ticket düğmeleri", "Soru / Hata / İstek", "Destek kanalındaki düğmeye basınca size özel kanal açılır.", "ticket"),
        new(".help", ".help", "Bu yardım menüsü.", "sunucu"),
        new("/arya status", "/arya status", "Bot ve sunucu durumu.", "mod", true),
        new("/arya user · permissions", "/arya permissions kullanici:@kişi", "Üye bilgisi ve ARIA izinleri.", "mod", true),
        new("/arya grant · revoke", "/arya grant izin:ARIA erişimi kullanici:@kişi", "ARIA uygulaması izni ver ya da kaldır.", "mod", true),
        new("/arya block · unblock", "/arya block kullanici:@kişi", "ARIA uygulamasını kullanmasını engelle.", "mod", true),
        new("/arya role", "/arya role kullanici:@kişi rol:@Rol islem:ekle", "Discord rolü ekle ya da çıkar.", "mod", true),
        new("/arya warn · warnings", "/arya warn kullanici:@kişi neden:...", "Uyarı ver, geçmişe bak.", "mod", true),
        new("/arya timeout · untimeout", "/arya timeout kullanici:@kişi dakika:10", "Sustur ya da susturmayı kaldır.", "mod", true),
        new("/arya kick · ban · unban · bans", "/arya ban kullanici:@kişi neden:...", "Atma ve banlama.", "mod", true),
        new("/arya ticketpanel · destek", "/arya ticketpanel", "Ticket düğmelerini koy, destekçileri yönet.", "mod", true),
        new("/arya logs", "/arya logs", "İşlem geçmişi.", "mod", true)
    };

    const int PageSize = 4;
    static readonly Dictionary<string, int> Colors = new()
    {
        ["mor"] = 0x8B5CF6, ["mavi"] = 0x3B82F6, ["kirmizi"] = 0xEF4444, ["yesil"] = 0x22C55E, ["sari"] = 0xFACC15,
        ["turuncu"] = 0xF97316, ["pembe"] = 0xEC4899, ["turkuaz"] = 0x14B8A6, ["beyaz"] = 0xF8FAFC, ["siyah"] = 0x111111
    };

    readonly DiscordApi _api;
    readonly Database _db;
    readonly Dictionary<string, DateTime> _lastCommand = new();
    readonly Dictionary<string, DateTime> _voice = new();
    readonly Dictionary<string, string> _channel = new(); // kullanıcı -> ses kanalı
    public Func<JsonElement, string, string, Task>? Play;
    public string? ChannelOf(string user) { lock (_voice) return _channel.GetValueOrDefault(user); }
    public List<string> MembersOf(string channel) { lock (_voice) return _channel.Where(c => c.Value == channel).Select(c => c.Key).ToList(); }
    string _afk = "";
    public Func<DateTime> Now = () => DateTime.UtcNow;

    public Profiles(DiscordApi api, Database db) { _api = api; _db = db; }

    static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static bool Flag(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    static object Silent => new { parse = Array.Empty<string>(), replied_user = false };

    Profile Read(string user) => _db.Read(d => d.Profiles.FirstOrDefault(p => p.UserId == user)) ?? new Profile { UserId = user };
    public void Edit(string user, Action<Profile> change) => _db.Write(d =>
    {
        var p = d.Profiles.FirstOrDefault(x => x.UserId == user);
        if (p is null) d.Profiles.Add(p = new Profile { UserId = user });
        change(p);
    });

    // ---- İstatistik ----
    void Count(string user) => Edit(user, p =>
    {
        p.Messages++;
        if (Now() - p.LastXp >= TimeSpan.FromSeconds(60)) { p.XpMessages++; p.LastXp = Now(); }
    });

    public void GuildReady(JsonElement g)
    {
        if (S(g, "id") != AriaIds.GuildId) return;
        _afk = S(g, "afk_channel_id");
        // Kopukken ayrılanların süresi bilinmez: açık kayıtlar yazılmadan bırakılır.
        lock (_voice) { _voice.Clear(); _channel.Clear(); }
        if (g.TryGetProperty("voice_states", out var states))
            foreach (var v in states.EnumerateArray()) Voice(v, false);
    }

    public bool InVoice(string user) { lock (_voice) return _voice.ContainsKey(user); }

    /// <summary>Ses süresi: AFK kanalı ve kendini sağırlaştırma sayılmaz.</summary>
    public void Voice(JsonElement v, bool checkGuild = true)
    {
        if (checkGuild && S(v, "guild_id") != AriaIds.GuildId) return;
        if (v.TryGetProperty("member", out var m) && m.TryGetProperty("user", out var u) && Flag(u, "bot")) return;
        var user = S(v, "user_id");
        if (user.Length == 0 || user == AriaIds.ClientId) return;
        var channel = S(v, "channel_id");
        bool counts = channel.Length > 0 && channel != _afk && !Flag(v, "self_deaf") && !Flag(v, "deaf");
        lock (_voice)
        {
            if (channel.Length > 0) _channel[user] = channel; else _channel.Remove(user);
            if (counts) { if (!_voice.ContainsKey(user)) _voice[user] = Now(); return; }
            if (_voice.Remove(user, out var since)) Edit(user, p => p.VoiceSeconds += (long)(Now() - since).TotalSeconds);
        }
    }

    static List<(string icon, string name, string how, bool have)> Badges(Profile p, bool owner) => new()
    {
        ("👑", "Yönetici", "ARIA ana yöneticisi", owner),
        ("💬", "İlk Adım", "İlk mesaj", p.Messages >= 1),
        ("🗨️", "Sohbetçi", "100 mesaj", p.Messages >= 100),
        ("📣", "Geveze", "1.000 mesaj", p.Messages >= 1000),
        ("🎧", "Ses Dostu", "Seste 1 saat", p.VoiceSeconds >= 3600),
        ("🌙", "Gece Nöbetçisi", "Seste 24 saat", p.VoiceSeconds >= 86400),
        ("⭐", "Yükselen", "5. seviye", p.Level >= 5),
        ("💎", "Efsane", "20. seviye", p.Level >= 20),
        ("🎮", "Oyuncu", "5 oyun galibiyeti", p.GameWins >= 5),
        ("🏆", "Şampiyon", "25 oyun galibiyeti", p.GameWins >= 25)
    };

    static string Span(long seconds) => $"{seconds / 3600} sa {seconds % 3600 / 60} dk";

    // ---- Metin komutları ----
    /// <summary>Her sunucu mesajı buradan geçer. Komut işlendiyse true döner.</summary>
    public async Task<bool> MessageAsync(JsonElement m)
    {
        if (S(m, "guild_id") != AriaIds.GuildId || !m.TryGetProperty("author", out var author) || Flag(author, "bot")) return false;
        var user = S(author, "id");
        var text = S(m, "content").Trim();
        var parts = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        var name = parts.Length > 0 ? parts[0].ToLower(CultureInfo.InvariantCulture).Replace('ı', 'i').Replace('ü', 'u').Replace('ş', 's').Replace('ğ', 'g').Replace('ö', 'o').Replace('ç', 'c') : "";
        if (!Commands.Any(c => c.Name == name)) { Count(user); return false; }

        lock (_lastCommand)
        {
            if (_lastCommand.TryGetValue(user, out var last) && Now() - last < TimeSpan.FromSeconds(1.5)) return true;
            _lastCommand[user] = Now();
        }
        var arg = parts.Length > 1 ? parts[1].Trim() : "";
        var channel = S(m, "channel_id");
        var reference = new { message_id = S(m, "id") };
        Task Say(string content) => _api.SendAsync(HttpMethod.Post, $"/channels/{channel}/messages", new { content, message_reference = reference, allowed_mentions = Silent });
        Task Show(object embed, object[]? components = null) => _api.SendAsync(HttpMethod.Post, $"/channels/{channel}/messages",
            new { embeds = new[] { embed }, components = components ?? Array.Empty<object>(), message_reference = reference, allowed_mentions = Silent });

        // Görüntüleme komutlarında etiketlenen kişi; düzenlemeler her zaman yazanın kendi profiline yapılır.
        var mention = Regex.Match(arg, @"^<@!?(\d+)>$");
        var target = mention.Success ? mention.Groups[1].Value : user;

        switch (name)
        {
            case var game when Commands.Any(c => c.Name == game && c.Category == "oyun"):
                if (Play != null) await Play(m, name, arg);
                break;
            case ".help":
                await Show(HelpHome(), HelpButtons(user, AriaIds.Owners.Contains(user)));
                break;
            case ".profil":
            case ".istatistik":
            case ".rozetler":
            {
                var member = await _api.MemberAsync(target);
                if (member is null) { await Say("Bu kişi sunucuda değil."); break; }
                await Show(name == ".profil" ? Card(member) : name == ".istatistik" ? Stats(member) : BadgeCard(member));
                break;
            }
            case ".rank":
                await Show(Rank(user, arg.StartsWith("ses", StringComparison.OrdinalIgnoreCase)));
                break;
            case ".profilduzenle":
            {
                var member = await _api.MemberAsync(user);
                if (member != null) await Show(Card(member), EditButtons(user));
                break;
            }
            case ".biyografi":
            case ".baslik":
            case ".renk":
            case ".banner":
                if (arg.Length == 0) await Say($"Kullanım: `{Commands.First(c => c.Name == name).Usage}`");
                else await Say(Set(user, name[1..], arg));
                break;
        }
        return true;
    }

    /// <summary>Hata varsa açıklamasını döner; yoksa kaydeder.</summary>
    public string Set(string user, string field, string value)
    {
        value = value.Trim();
        bool clear = value.Equals("sil", StringComparison.OrdinalIgnoreCase) || value.Length == 0;
        if (field is "biyografi" or "baslik")
        {
            int max = field == "biyografi" ? 200 : 32;
            if (clear) value = "";
            else if (value.Length > max) return $"En çok {max} karakter olabilir ({value.Length} yazdın).";
            else if (Regex.IsMatch(value, @"(https?://|discord\.gg/|discord\.com/invite)", RegexOptions.IgnoreCase)) return "Bağlantı ve davet eklenemez.";
            Edit(user, p => { if (field == "biyografi") p.Bio = value; else p.Title = value; });
            return clear ? "Silindi." : "Kaydedildi. `.profil` ile bakabilirsin.";
        }
        if (field == "renk")
        {
            var key = value.ToLower(new CultureInfo("tr-TR")).Replace('ı', 'i').Replace('ş', 's');
            if (!Colors.TryGetValue(key, out var color))
            {
                var hex = value.TrimStart('#');
                if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, null, out color))
                    return "Renk anlaşılamadı. Örnek: `.renk mor` ya da `.renk #ff8800`. Hazır renkler: " + string.Join(", ", Colors.Keys);
            }
            Edit(user, p => p.Color = color);
            return "Profil rengin güncellendi.";
        }
        if (field == "banner")
        {
            if (!clear && (value.Length > 400 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https"
                           || !Regex.IsMatch(uri.AbsolutePath, @"\.(png|jpe?g|gif|webp)$", RegexOptions.IgnoreCase)))
                return "https ile başlayan bir resim bağlantısı ver (png, jpg, gif, webp).";
            Edit(user, p => p.Banner = clear ? "" : value);
            return clear ? "Banner kaldırıldı." : "Banner kaydedildi. Not: Discord'a yüklenen dosya bağlantıları bir süre sonra çalışmayabilir.";
        }
        return "Bilinmeyen alan.";
    }

    // ---- Kartlar ----
    object Card(Member m)
    {
        var p = Read(m.Id);
        var badges = string.Join(" ", Badges(p, AriaIds.Owners.Contains(m.Id)).Where(b => b.have).Select(b => b.icon));
        return new
        {
            author = new { name = p.Title.Length > 0 ? p.Title : "Profil" },
            title = m.Display,
            description = p.Bio.Length > 0 ? p.Bio : "_Henüz biyografi yok. `.biyografi` ile ekle._",
            color = p.Color,
            thumbnail = new { url = m.Avatar },
            image = p.Banner.Length > 0 ? new { url = p.Banner } : null,
            fields = new[]
            {
                new { name = "Seviye", value = $"{p.Level}  •  {p.Xp:N0} XP", inline = true },
                new { name = "Mesaj", value = p.Messages.ToString("N0"), inline = true },
                new { name = "Seste", value = Span(p.VoiceSeconds), inline = true },
                new { name = "Rozetler", value = badges.Length > 0 ? badges : "Henüz yok", inline = false }
            },
            footer = new { text = "@" + m.Name }
        };
    }

    object Stats(Member m)
    {
        var p = Read(m.Id);
        long next = 100L * (p.Level + 1) * (p.Level + 1), floor = 100L * p.Level * p.Level;
        int filled = (int)Math.Clamp((p.Xp - floor) * 10 / Math.Max(1, next - floor), 0, 10);
        return new
        {
            title = m.Display + " · İstatistik", color = p.Color, thumbnail = new { url = m.Avatar },
            description = $"**Seviye {p.Level}**\n`{new string('█', filled)}{new string('░', 10 - filled)}` {p.Xp:N0} / {next:N0} XP\n\n" +
                          $"💬 Mesaj: **{p.Messages:N0}**\n🎧 Seste: **{Span(p.VoiceSeconds)}**",
            footer = new { text = "XP: dakikada en fazla 1 mesaj (15) ve seste her dakika (5). Sayım botun kurulduğu günden başlar." }
        };
    }

    object BadgeCard(Member m)
    {
        var p = Read(m.Id);
        return new
        {
            title = m.Display + " · Rozetler", color = p.Color,
            description = string.Join("\n", Badges(p, AriaIds.Owners.Contains(m.Id)).Select(b => b.have ? $"{b.icon} **{b.name}** — {b.how}" : $"🔒 {b.name} — {b.how}"))
        };
    }

    object Rank(string user, bool voice)
    {
        var all = _db.Read(d => d.Profiles.ToList()).Where(p => voice ? p.VoiceSeconds > 0 : p.Xp > 0)
            .OrderByDescending(p => voice ? p.VoiceSeconds : p.Xp).ToList();
        string Line(Profile p, int i) => $"**{i + 1}.** <@{p.UserId}> — " + (voice ? Span(p.VoiceSeconds) : $"seviye {p.Level}, {p.Xp:N0} XP");
        var lines = all.Take(10).Select(Line).ToList();
        int mine = all.FindIndex(p => p.UserId == user);
        if (mine >= 10) lines.Add("…\n" + Line(all[mine], mine));
        return new { title = voice ? "Ses sıralaması" : "XP sıralaması", color = 0x8B5CF6, description = lines.Count > 0 ? string.Join("\n", lines) : "Henüz veri yok." };
    }

    // ---- Yardım menüsü ----
    static object Button(string label, string id, int style = 2, bool disabled = false) => new { type = 2, style, label, custom_id = id, disabled };
    static object Row(IEnumerable<object> buttons) => new { type = 1, components = buttons.ToArray() };

    static object HelpHome() => new
    {
        title = "ARIA Yardım", color = 0x8B5CF6,
        description = "Aşağıdan bir kategori seç. Komutlar `.` ile başlar.\nÖrnek: `.profil` ya da `.renk mor`"
    };

    static object[] HelpButtons(string user, bool admin)
    {
        var buttons = Categories.Where(c => admin || !c.Admin).Select(c => Button(c.Title, $"help:{c.Key}:0:{user}", c.Admin ? 4 : 1)).ToList();
        return buttons.Chunk(3).Select(Row).ToArray();
    }

    static (object embed, object[] components) HelpPage(string key, int page, string user)
    {
        var list = Commands.Where(c => c.Category == key).ToList();
        int pages = Math.Max(1, (list.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);
        var embed = new
        {
            title = Categories.First(c => c.Key == key).Title, color = 0x8B5CF6,
            fields = list.Skip(page * PageSize).Take(PageSize).Select(c => new { name = c.Name, value = $"{c.Text}\nÖrnek: `{c.Usage}`", inline = false }).ToArray(),
            footer = new { text = $"Sayfa {page + 1}/{pages}" }
        };
        var row = Row(new[]
        {
            Button("◀ Önceki", $"help:{key}:{page - 1}:{user}", 2, page == 0),
            Button("🏠 Kategoriler", $"help:home:0:{user}", 1),
            Button("Sonraki ▶", $"help:{key}:{page + 1}:{user}", 2, page >= pages - 1)
        });
        return (embed, new[] { row });
    }

    static object[] EditButtons(string user) => new[]
    {
        Row(new[] { Button("Biyografi", $"prof:biyografi:{user}", 1), Button("Unvan", $"prof:baslik:{user}", 1), Button("Renk", $"prof:renk:{user}", 1), Button("Banner", $"prof:banner:{user}", 1) }),
        Row(new[] { Button("Profili temizle", $"prof:temizle:{user}", 4) })
    };

    public static bool Handles(string customId) => customId.StartsWith("help:") || customId.StartsWith("prof:") || customId.StartsWith("profm:");

    public async Task InteractionAsync(JsonElement i)
    {
        if (S(i, "guild_id") != AriaIds.GuildId || !i.TryGetProperty("member", out var member)) return;
        var user = S(member.GetProperty("user"), "id");
        var data = i.GetProperty("data");
        var parts = S(data, "custom_id").Split(':');
        Task Respond(object body) => _api.SendAsync(HttpMethod.Post, $"/interactions/{S(i, "id")}/{S(i, "token")}/callback", body);
        Task Private(string content) => Respond(new { type = 4, data = new { content, flags = 64, allowed_mentions = Silent } });

        // Kimlik, düğmeye gömülü sahip ile tıklayanın karşılaştırılmasıyla denetlenir.
        if (parts[^1] != user) { await Private("Bu menü başkasına ait. Kendin için `.help` ya da `.profilduzenle` yaz."); return; }

        if (parts[0] == "help" && parts.Length == 4)
        {
            bool admin = AriaIds.Owners.Contains(user);
            if (parts[1] == "home")
            {
                await Respond(new { type = 7, data = new { embeds = new[] { HelpHome() }, components = HelpButtons(user, admin) } });
                return;
            }
            var category = Categories.FirstOrDefault(c => c.Key == parts[1]);
            if (category.Key is null || (category.Admin && !admin)) { await Private("Bu bölüme erişimin yok."); return; }
            var (embed, components) = HelpPage(category.Key, int.TryParse(parts[2], out var p) ? p : 0, user);
            // Yönetici komutları kanaldaki herkese görünmesin: yalnızca tıklayana gösterilir.
            bool hidden = i.TryGetProperty("message", out var msg) && msg.TryGetProperty("flags", out var f) && (f.GetInt32() & 64) != 0;
            if (category.Admin && !hidden) await Respond(new { type = 4, data = new { embeds = new[] { embed }, components, flags = 64 } });
            else await Respond(new { type = 7, data = new { embeds = new[] { embed }, components } });
        }
        else if (parts[0] == "prof" && parts.Length == 3)
        {
            if (parts[1] == "temizle")
            {
                Edit(user, p => { p.Bio = p.Title = p.Banner = ""; p.Color = 0x8B5CF6; });
                await Private("Profilin sıfırlandı. İstatistiklerin korunur.");
                return;
            }
            var label = parts[1] switch { "biyografi" => "Biyografi", "baslik" => "Unvan", "renk" => "Renk (mor, mavi ya da #ff8800)", "banner" => "Banner bağlantısı (https)", _ => "" };
            if (label.Length == 0) return;
            await Respond(new
            {
                type = 9,
                data = new
                {
                    custom_id = $"profm:{parts[1]}:{user}", title = "Profili düzenle",
                    components = new[] { new { type = 1, components = new[] { new { type = 4, custom_id = "deger", style = parts[1] == "biyografi" ? 2 : 1, label, required = false, max_length = parts[1] == "banner" ? 400 : parts[1] == "biyografi" ? 200 : 32 } } } }
                }
            });
        }
        else if (parts[0] == "profm" && parts.Length == 3)
        {
            var value = data.GetProperty("components")[0].GetProperty("components")[0].GetProperty("value").GetString() ?? "";
            await Private(parts[1] == "renk" && value.Trim().Length == 0 ? "Renk boş bırakıldı, değişmedi." : Set(user, parts[1], value));
        }
    }
}
