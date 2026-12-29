using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Aria.Server;

/// <summary>Oturum profili ve Sunucu Yönetimi uçları. Her veri Discord'dan ya da veritabanından gelir.</summary>
public sealed partial class ServerHost
{
    (Guild? guild, DateTime at) _guild;

    async Task<Guild?> CachedGuildAsync()
    {
        if (_guild.guild != null && DateTime.UtcNow - _guild.at < TimeSpan.FromSeconds(60)) return _guild.guild;
        try { _guild = (await _api.GuildAsync(), DateTime.UtcNow); }
        catch (Exception ex) { Log("Sunucu bilgisi alınamadı: " + ex.Message); }
        return _guild.guild;
    }

    Session? FindSession(string bearer)
    {
        var hash = Keys.Hash(bearer);
        return _db.Read(d => d.Sessions.FirstOrDefault(s => s.Hash == hash && s.Expires > DateTime.UtcNow));
    }

    static string TopRole(Guild? g, Member m)
    {
        var top = g?.Roles.Where(r => m.Roles.Contains(r.Id)).OrderByDescending(r => r.Position).FirstOrDefault();
        if (top != null) return top.Name;
        return g?.OwnerId == m.Id ? "Sunucu Sahibi" : "Rolsüz üye";
    }

    async Task<(int, object)> SessionAsync(string bearer, bool refresh)
    {
        var session = FindSession(bearer);
        if (session is null) return (401, new { stage = "signed_out", error = "Oturum yok ya da iptal edildi." });
        if (refresh && _members.TryGetValue(session.UserId, out var old) && DateTime.UtcNow - old.at > TimeSpan.FromSeconds(3))
            _members.TryRemove(session.UserId, out _);
        var m = await MembershipAsync(session.UserId);
        // Üyelik bilinmiyorsa "üye değil" denmez.
        if (m is null && !_members.ContainsKey(session.UserId)) return (503, new { stage = "unknown", error = "Discord'a ulaşılamıyor, üyelik doğrulanamadı." });
        var v = _access.Evaluate(session.UserId, m?.Roles, m != null);
        var g = await CachedGuildAsync();
        var blocked = _db.Read(d => d.Blocks.Any(b => b.UserId == session.UserId && (b.Until is null || b.Until > DateTime.UtcNow)));
        var stage = v.Allowed ? "ok" : m is null ? "not_member" : blocked && !v.Owner ? "blocked" : "no_access";
        var profile = new
        {
            id = session.UserId,
            name = m?.Name ?? session.Name,
            display = m?.Display ?? session.Name,
            avatar = m?.Avatar ?? "",
            member = m != null,
            role = m is null ? "" : TopRole(g, m),
            guild = g?.Name ?? "",
            members = g?.Members ?? 0,
            online = g?.Online ?? 0,
            owner = v.Owner,
            caps = v.Caps,
            stage,
            error = v.Reason,
            bot = _gateway.State
        };
        return (v.Allowed ? 200 : 403, profile);
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    async Task<(int, object)> ManageAsync(string bearer, string route, Dictionary<string, string> query, string body)
    {
        var session = FindSession(bearer);
        if (session is null) return (401, new { error = "Oturum yok." });
        if (!AriaIds.Owners.Contains(session.UserId)) return (403, new { error = "Bu bölüm yalnızca ARIA yöneticilerine açık." });
        try
        {
            if (await MembershipAsync(session.UserId) is null) return (403, new { error = "Sunucu üyeliğin doğrulanamadı." });
            switch (route)
            {
                case "GET /manage/members": return (200, await MemberListAsync());
                case "GET /manage/member": return (200, await MemberDetailAsync(query.GetValueOrDefault("id") ?? ""));
                case "GET /manage/roles": return (200, await RolesAsync());
                case "GET /manage/logs": return (200, new { lines = await LogLinesAsync() });
                case "GET /manage/status": return (200, new { text = StatusText(), bot = _gateway.State });
                case "GET /manage/overview":
                {
                    var g = await CachedGuildAsync();
                    var now = DateTime.UtcNow;
                    return (200, new { guild = g?.Name ?? "", members = g?.Members ?? 0, online = g?.Online ?? 0, bot = _gateway.State,
                        tickets = _db.Read(d => d.Tickets.Count(t => t.Open)), grants = _db.Read(d => d.Grants.Count(x => x.Cap == Caps.Access && (x.Until is null || x.Until > now))) });
                }
                case "POST /manage/bot":
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.GetProperty("on").GetBoolean()) return (200, new { text = StartBot() });
                    await _gateway.StopAsync();
                    return (200, new { text = "Bot durduruldu." });
                }
                case "POST /manage/action":
                {
                    using var doc = JsonDocument.Parse(body);
                    var args = doc.RootElement.GetProperty("args").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
                    // Discord komutlarıyla aynı kod: aynı korumalar, aynı kayıtlar.
                    var text = await _commands.RunAsync(session.UserId, Str(doc.RootElement, "sub"), args);
                    return (200, new { text = await ReadableAsync(text) });
                }
                case "POST /manage/invite": return (200, new { url = await CreateInviteAsync(session.UserId) });
                default: return (404, new { error = "yok" });
            }
        }
        catch (DiscordException ex)
        {
            Log($"Discord {ex.Status}: {route}");
            return (502, new { error = ex.Status == 403 ? "Botun bu işlem için Discord yetkisi yetmiyor (bot rolünü yukarı taşı)." : $"Discord hatası ({ex.Status})." });
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (400, new { error = "Geçersiz istek." });
        }
        catch (HttpRequestException) { return (502, new { error = "Discord'a ulaşılamıyor." }); }
    }

    async Task<object> MemberListAsync()
    {
        var members = await _api.MembersAsync();
        var g = await CachedGuildAsync();
        foreach (var m in members) _members[m.Id] = (m, DateTime.UtcNow);
        return new
        {
            members = members.OrderByDescending(m => AriaIds.Owners.Contains(m.Id)).ThenBy(m => m.Display, StringComparer.CurrentCultureIgnoreCase).Select(m => new
            {
                id = m.Id, name = m.Name, display = m.Display, avatar = m.Avatar, bot = m.Bot, role = TopRole(g, m),
                owner = AriaIds.Owners.Contains(m.Id), access = _access.Evaluate(m.Id, m.Roles, true).Allowed
            })
        };
    }

    async Task<object> MemberDetailAsync(string id)
    {
        var m = await _api.MemberAsync(id) ?? throw new DiscordException(404, "üye yok");
        _members[id] = (m, DateTime.UtcNow);
        var v = _access.Evaluate(id, m.Roles, true);
        var now = DateTime.UtcNow;
        return _db.Read(d => (object)new
        {
            id, name = m.Name, display = m.Display, avatar = m.Avatar, roles = m.Roles, owner = v.Owner,
            timeout = m.TimeoutUntil ?? "",
            access = v.Allowed,
            blocked = d.Blocks.Any(b => b.UserId == id && (b.Until is null || b.Until > now)),
            effective = v.Caps,
            own = d.Grants.Where(x => !x.IsRole && x.Subject == id && (x.Until is null || x.Until > now)).Select(x => x.Cap).ToArray(),
            warnings = d.Warnings.Where(w => w.UserId == id).Select(w => $"{w.At.ToLocalTime():dd.MM.yyyy} · {w.Reason}").ToArray()
        });
    }

    async Task<object> RolesAsync()
    {
        var g = await CachedGuildAsync() ?? throw new DiscordException(503, "sunucu bilgisi yok");
        var now = DateTime.UtcNow;
        return new
        {
            roles = g.Roles.Where(r => r.Id != g.Id).OrderByDescending(r => r.Position).Select(r => new
            {
                id = r.Id, name = r.Name, managed = r.Managed,
                caps = _db.Read(d => d.Grants.Where(x => x.IsRole && x.Subject == r.Id && (x.Until is null || x.Until > now)).Select(x => x.Cap).ToArray())
            })
        };
    }

    /// <summary>Discord'a özgü &lt;@id&gt; ve &lt;t:..&gt; biçimlerini masaüstünde okunur hale getirir.</summary>
    async Task<string> ReadableAsync(string text)
    {
        var g = await CachedGuildAsync();
        text = Regex.Replace(text, @"<@&(\d+)>", m => "@" + (g?.Roles.FirstOrDefault(r => r.Id == m.Groups[1].Value)?.Name ?? m.Groups[1].Value));
        text = Regex.Replace(text, @"<@(\d+)>", m => _members.TryGetValue(m.Groups[1].Value, out var c) && c.member != null ? c.member.Display : m.Groups[1].Value);
        return Regex.Replace(text, @"<t:(\d+):f>", m => DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value)).ToLocalTime().ToString("dd.MM.yyyy HH:mm"));
    }

    async Task<string[]> LogLinesAsync()
    {
        var logs = _db.Read(d => d.Audits.TakeLast(100).Reverse().ToList());
        var lines = new List<string>();
        foreach (var x in logs)
            lines.Add(await ReadableAsync($"{x.At.ToLocalTime():dd.MM HH:mm}  <@{x.Actor}>  {x.Action}  <@{x.Target}>  {x.Detail}"));
        return lines.ToArray();
    }

    /// <summary>Tek kullanımlık, 7 gün geçerli davet.</summary>
    async Task<string> CreateInviteAsync(string actor)
    {
        var channels = await _api.SendAsync(HttpMethod.Get, $"/guilds/{AriaIds.GuildId}/channels");
        var channel = channels.EnumerateArray().Where(c => c.GetProperty("type").GetInt32() == 0)
            .OrderBy(c => c.GetProperty("position").GetInt32()).Select(c => c.GetProperty("id").GetString()).FirstOrDefault()
            ?? throw new DiscordException(404, "metin kanalı yok");
        var invite = await _api.SendAsync(HttpMethod.Post, $"/channels/{channel}/invites", new { max_age = 604800, max_uses = 1, unique = true }, "ARIA: " + actor);
        _db.Log(actor, "davet", actor, "7 gün, tek kullanımlık");
        return "https://discord.gg/" + invite.GetProperty("code").GetString();
    }
}
