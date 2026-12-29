using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria.Server;

/// <summary>/arya komutları. Hepsi yalnızca iki ana yöneticiye açıktır.</summary>
public sealed class Commands
{
    readonly DiscordApi _api;
    readonly Database _db;
    readonly Access _access;
    public Func<string> Status = () => "";
    public Func<string, Task>? Panel;
    /// <summary>Kullanıcının üyeliği/erişimi değişti: önbellek ve gerekirse oturumlar düşürülür.</summary>
    public Action<string, bool> Changed = (_, _) => { };

    public Commands(DiscordApi api, Database db, Access access) { _api = api; _db = db; _access = access; }

    // ---- Komut tanımı ----
    static object Opt(int type, string name, string desc, bool required = false, object[]? choices = null)
        => choices is null ? new { type, name, description = desc, required } : new { type, name, description = desc, required, choices };
    static object Sub(string name, string desc, params object[] options) => new { type = 1, name, description = desc, options };

    public static object[] Definition()
    {
        var perms = new[] { new { name = "ARIA erişimi", value = Caps.Access }, new { name = "Tüm özellikler", value = "all" } }
            .Concat(Caps.All.Select(c => new { name = c.Value, value = c.Key })).Cast<object>().ToArray();
        var user = Opt(6, "kullanici", "Kullanıcı", true);
        var reason = Opt(3, "neden", "Neden");
        var minutes = Opt(4, "dakika", "Süre (dakika). Boşsa kalıcı");
        var target = new[] { Opt(3, "izin", "İzin", true, perms), Opt(6, "kullanici", "Kullanıcı"), Opt(8, "rol", "Rol"), minutes };
        return new object[]
        {
            new
            {
                name = "arya", description = "ARIA yönetimi",
                options = new[]
                {
                    Sub("status", "Bot ve sunucu durumu"),
                    Sub("ticketpanel", "Bu kanala ticket açma düğmelerini koy"),
                    Sub("destek", "Ticket'larda etiketlenecek destekçiler",
                        Opt(3, "islem", "İşlem", true, new object[] { new { name = "ekle", value = "add" }, new { name = "çıkar", value = "remove" }, new { name = "listele", value = "list" } }),
                        Opt(6, "kullanici", "Kullanıcı"), Opt(8, "rol", "Rol")),
                    Sub("user", "Kullanıcı bilgisi", user),
                    Sub("permissions", "Kişinin ARIA uygulamasındaki izinleri", user),
                    Sub("grant", "ARIA uygulamasında izin ver (Discord rolü değildir)", target),
                    Sub("revoke", "ARIA uygulamasındaki izni kaldır", Opt(3, "izin", "İzin", true, perms), Opt(6, "kullanici", "Kullanıcı"), Opt(8, "rol", "Rol")),
                    Sub("block", "ARIA uygulamasını kullanamasın (sunucuda kalır)", user, minutes, reason),
                    Sub("unblock", "ARIA uygulaması engelini kaldır", user),
                    Sub("role", "Discord rolü ekle/çıkar", user, Opt(8, "rol", "Rol", true),
                        Opt(3, "islem", "İşlem", true, new object[] { new { name = "ekle", value = "add" }, new { name = "çıkar", value = "remove" } })),
                    Sub("warn", "Uyarı ver", user, Opt(3, "neden", "Neden", true)),
                    Sub("warnings", "Uyarı geçmişi", user),
                    Sub("timeout", "Sustur", user, Opt(4, "dakika", "1-40320", true), reason),
                    Sub("untimeout", "Susturmayı kaldır", user),
                    Sub("kick", "Sunucudan at", user, reason),
                    Sub("ban", "Discord'dan banla", user, reason),
                    Sub("unban", "Discord banını kaldır", Opt(3, "kimlik", "Kullanıcı ID", true)),
                    Sub("bans", "Banlı kullanıcılar"),
                    Sub("logs", "İşlem ve izin geçmişi", Opt(6, "kullanici", "Kullanıcı"))
                }
            }
        };
    }

    public Task RegisterAsync()
        => _api.SendAsync(HttpMethod.Put, $"/applications/{AriaIds.ClientId}/guilds/{AriaIds.GuildId}/commands", Definition());

    // ---- Etkileşim ----
    public async Task HandleAsync(JsonElement i)
    {
        if (i.GetProperty("type").GetInt32() != 2 || i.GetProperty("data").GetProperty("name").GetString() != "arya") return;
        var id = i.GetProperty("id").GetString();
        var token = i.GetProperty("token").GetString();
        // Önce "düşünüyor" yanıtı (yalnızca komutu yazana görünür); Discord 3 saniye bekler.
        await _api.SendAsync(HttpMethod.Post, $"/interactions/{id}/{token}/callback", new { type = 5, data = new { flags = 64 } });

        string reply;
        try
        {
            var actor = i.TryGetProperty("member", out var m) ? m.GetProperty("user").GetProperty("id").GetString()! : "";
            var guild = i.TryGetProperty("guild_id", out var g) ? g.GetString() : null;
            if (guild != AriaIds.GuildId || !AriaIds.Owners.Contains(actor)) reply = "Bu komutlar yalnızca ARIA yöneticileri içindir.";
            else
            {
                var sub = i.GetProperty("data").GetProperty("options")[0];
                var args = new Dictionary<string, string>();
                if (sub.TryGetProperty("options", out var os))
                    foreach (var o in os.EnumerateArray()) args[o.GetProperty("name").GetString()!] = o.GetProperty("value").ToString();
                if (i.TryGetProperty("channel_id", out var ch)) args["_kanal"] = ch.GetString()!;
                reply = await RunAsync(actor, sub.GetProperty("name").GetString()!, args);
            }
        }
        catch (DiscordException ex)
        {
            reply = ex.Status == 403 ? "Botun yetkisi yetmiyor. Bot rolünü hedef rolün üstüne taşı ve izinlerini kontrol et."
                  : ex.Status == 404 ? "Bulunamadı." : $"Discord hatası ({ex.Status}).";
        }
        catch (Exception ex) { reply = "İşlem yapılamadı: " + ex.Message; }

        if (reply.Length > 1900) reply = reply[..1900] + "…";
        await _api.SendAsync(HttpMethod.Patch, $"/webhooks/{AriaIds.ClientId}/{token}/messages/@original",
            new { content = reply, allowed_mentions = new { parse = Array.Empty<string>() } });
    }

    static DateTime? Until(Dictionary<string, string> a)
        => a.TryGetValue("dakika", out var d) && long.TryParse(d, out var m) && m > 0 ? DateTime.UtcNow.AddMinutes(Math.Min(m, 525_600 * 5L)) : null;
    static string When(DateTime? t) => t is null ? "kalıcı" : $"<t:{new DateTimeOffset(DateTime.SpecifyKind(t.Value, DateTimeKind.Utc)).ToUnixTimeSeconds()}:f> tarihine kadar";

    public async Task<string> RunAsync(string actor, string sub, Dictionary<string, string> a)
    {
        var user = a.GetValueOrDefault("kullanici") ?? "";
        var role = a.GetValueOrDefault("rol") ?? "";
        var reason = a.GetValueOrDefault("neden") ?? "";
        var g = $"/guilds/{AriaIds.GuildId}";

        bool harmful = sub is "warn" or "timeout" or "kick" or "ban" or "block" or "revoke" || (sub == "role" && a.GetValueOrDefault("islem") == "remove");
        if (harmful && AriaIds.Owners.Contains(user)) return "Ana yöneticiler korumalıdır: bu işlem onlara uygulanamaz.";
        if (user == AriaIds.ClientId) return "Bu işlem botun kendisine uygulanamaz.";
        if (user.Length > 0 && !user.All(char.IsDigit)) return "Geçersiz kullanıcı.";

        switch (sub)
        {
            case "status":
                return Status();
            case "ticketpanel":
            {
                var channel = a.GetValueOrDefault("_kanal") ?? "";
                if (channel.Length == 0 || Panel is null) return "Bu komutu ticket düğmelerinin duracağı kanalda yaz.";
                await Panel(channel);
                return "Ticket düğmeleri bu kanala eklendi.";
            }
            case "destek":
            {
                var op = a.GetValueOrDefault("islem");
                if (op == "list")
                {
                    var list = _db.Read(d => d.Staff.Select(s => s.IsRole ? $"<@&{s.Id}>" : $"<@{s.Id}>").ToList());
                    return "Her ticket'ta: iki yönetici" + (list.Count == 0 ? "." : " ve " + string.Join(", ", list));
                }
                if ((user.Length == 0) == (role.Length == 0)) return "Kullanıcı ya da rolden tam olarak birini seç.";
                if (role == AriaIds.GuildId) return "@everyone destekçi yapılamaz.";
                var helper = role.Length > 0 ? new Helper(role, true) : new Helper(user, false);
                _db.Write(d => { d.Staff.RemoveAll(s => s == helper); if (op == "add") d.Staff.Add(helper); });
                _db.Log(actor, "destek-" + op, helper.Id);
                var name = helper.IsRole ? $"<@&{helper.Id}>" : $"<@{helper.Id}>";
                return op == "add" ? $"{name} destek ekibine eklendi. Yeni ticket'larda etiketlenir ve görebilir." : $"{name} destek ekibinden çıkarıldı.";
            }
            case "user":
            {
                var m = await _api.MemberAsync(user);
                var warns = _db.Read(d => d.Warnings.Count(w => w.UserId == user));
                if (m is null) return $"<@{user}> sunucuda değil. Uyarı sayısı: {warns}.";
                return $"<@{user}> ({m.Name})\nRoller: {(m.Roles.Length == 0 ? "yok" : string.Join(" ", m.Roles.Select(r => $"<@&{r}>")))}\n" +
                       $"Susturma: {m.TimeoutUntil ?? "yok"}\nUyarı: {warns}";
            }
            case "permissions":
            {
                var m = await _api.MemberAsync(user);
                var v = _access.Evaluate(user, m?.Roles, m != null);
                if (!v.Allowed) return $"<@{user}>: erişim yok. {v.Reason}";
                return $"<@{user}>{(v.Owner ? " (ana yönetici)" : "")}: erişim var.\n" + string.Join(", ", v.Caps.Select(c => Caps.All[c]).DefaultIfEmpty("Hiçbir özellik yok"));
            }
            case "grant":
            case "revoke":
            {
                if ((user.Length == 0) == (role.Length == 0)) return "Kullanıcı ya da rol seçeneklerinden tam olarak birini doldur.";
                if (role == AriaIds.GuildId) return "@everyone rolüne izin verilemez.";
                var perm = a.GetValueOrDefault("izin") ?? "";
                if (perm != Caps.Access && perm != "all" && !Caps.All.ContainsKey(perm)) return "Bilinmeyen izin.";
                bool isRole = role.Length > 0;
                var subject = isRole ? role : user;
                if (!isRole && AriaIds.Owners.Contains(subject)) return "Ana yöneticiler zaten tüm izinlere sahiptir.";
                var caps = perm == "all" ? Caps.All.Keys.Append(Caps.Access).ToArray() : new[] { perm };
                var until = Until(a);
                var who = isRole ? $"<@&{role}>" : $"<@{user}>";
                _db.Write(d =>
                {
                    d.Grants.RemoveAll(x => x.Subject == subject && x.IsRole == isRole && caps.Contains(x.Cap));
                    if (sub == "grant") d.Grants.AddRange(caps.Select(c => new Grant(subject, isRole, c, until, actor, DateTime.UtcNow)));
                });
                _db.Log(actor, sub, subject, perm + (sub == "grant" ? " " + (until?.ToString("u") ?? "kalıcı") : ""));
                Changed(isRole ? "" : subject, sub == "revoke" && (perm == Caps.Access || perm == "all"));
                if (sub == "revoke") return $"{who}: izin kaldırıldı ({perm}).";
                var note = perm != Caps.Access && perm != "all" ? "\nNot: giriş için ayrıca \"ARIA erişimi\" izni gerekir." : "";
                if (isRole) note += "\nDikkat: bu role sonradan eklenen herkes de aynı izni alır.";
                return $"{who}: izin verildi ({perm}), {When(until)}.{note}";
            }
            case "block":
            {
                var until = Until(a);
                _db.Write(d => { d.Blocks.RemoveAll(b => b.UserId == user); d.Blocks.Add(new Block(user, until, reason, actor)); });
                _db.Log(actor, "block", user, reason);
                Changed(user, true);
                return $"<@{user}> için ARIA erişimi kapatıldı ({When(until)}). Discord üyeliği etkilenmedi.";
            }
            case "unblock":
                _db.Write(d => d.Blocks.RemoveAll(b => b.UserId == user));
                _db.Log(actor, "unblock", user);
                Changed(user, false);
                return $"<@{user}> için kısıtlama kaldırıldı.";
            case "role":
            {
                if (role == AriaIds.GuildId) return "@everyone rolü değiştirilemez.";
                bool add = a.GetValueOrDefault("islem") == "add";
                await _api.SendAsync(add ? HttpMethod.Put : HttpMethod.Delete, $"{g}/members/{user}/roles/{role}", reason: "ARIA: " + actor);
                _db.Log(actor, add ? "role-add" : "role-remove", user, role);
                Changed(user, false);
                return $"<@{user}>: <@&{role}> rolü {(add ? "eklendi" : "çıkarıldı")}.";
            }
            case "warn":
                _db.Write(d => d.Warnings.Add(new Warning(user, reason, actor, DateTime.UtcNow)));
                _db.Log(actor, "warn", user, reason);
                return $"<@{user}> uyarıldı. Toplam uyarı: {_db.Read(d => d.Warnings.Count(w => w.UserId == user))}.";
            case "warnings":
            {
                var list = _db.Read(d => d.Warnings.Where(w => w.UserId == user).TakeLast(15).ToList());
                return list.Count == 0 ? "Uyarı yok." : string.Join("\n", list.Select(w => $"{w.At:yyyy-MM-dd} · {w.Reason} (<@{w.By}>)"));
            }
            case "timeout":
            case "untimeout":
            {
                string? until = null;
                if (sub == "timeout")
                {
                    if (!long.TryParse(a.GetValueOrDefault("dakika"), out var min) || min < 1 || min > 40320) return "Süre 1 ile 40320 dakika (28 gün) arasında olmalı.";
                    until = DateTime.UtcNow.AddMinutes(min).ToString("yyyy-MM-ddTHH:mm:ssZ");
                }
                await _api.SendAsync(HttpMethod.Patch, $"{g}/members/{user}", new { communication_disabled_until = until }, $"ARIA {actor}: {reason}");
                _db.Log(actor, sub, user, until ?? "");
                return sub == "timeout" ? $"<@{user}> susturuldu." : $"<@{user}> için susturma kaldırıldı.";
            }
            case "kick":
                await _api.SendAsync(HttpMethod.Delete, $"{g}/members/{user}", reason: $"ARIA {actor}: {reason}");
                _db.Log(actor, "kick", user, reason);
                Changed(user, true);
                return $"<@{user}> sunucudan atıldı.";
            case "ban":
                await _api.SendAsync(HttpMethod.Put, $"{g}/bans/{user}", new { delete_message_seconds = 0 }, $"ARIA {actor}: {reason}");
                _db.Log(actor, "ban", user, reason);
                Changed(user, true);
                return $"<@{user}> Discord sunucusundan banlandı. ARIA izin kayıtları ayrıca tutulur (gerekirse /arya revoke).";
            case "unban":
            {
                var target = a.GetValueOrDefault("kimlik")?.Trim() ?? "";
                if (target.Length is < 15 or > 22 || !target.All(char.IsDigit)) return "Geçerli bir kullanıcı ID gir.";
                await _api.SendAsync(HttpMethod.Delete, $"{g}/bans/{target}", reason: "ARIA: " + actor);
                _db.Log(actor, "unban", target);
                return $"<@{target}> banı kaldırıldı.";
            }
            case "bans":
            {
                var bans = await _api.SendAsync(HttpMethod.Get, $"{g}/bans?limit=50");
                var lines = bans.EnumerateArray().Select(b => $"<@{b.GetProperty("user").GetProperty("id").GetString()}> {b.GetProperty("user").GetProperty("username").GetString()}").ToList();
                return lines.Count == 0 ? "Banlı kullanıcı yok." : string.Join("\n", lines);
            }
            case "logs":
            {
                var logs = _db.Read(d => d.Audits.Where(x => user.Length == 0 || x.Target == user || x.Actor == user).TakeLast(15).ToList());
                return logs.Count == 0 ? "Kayıt yok." : string.Join("\n", logs.Select(x => $"{x.At:MM-dd HH:mm} <@{x.Actor}> {x.Action} {x.Target} {x.Detail}"));
            }
            default:
                return "Bilinmeyen komut.";
        }
    }
}
