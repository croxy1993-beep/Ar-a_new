using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Aria.Server;

static class ProfileTests
{
    public static async Task Run(Action<string, bool> check, FakeDiscord fake, ServerHost host, Func<Func<bool>, int, Task<bool>> until)
    {
        const string Owner = FakeDiscord.Owner1, User = FakeDiscord.Guest;
        fake.Members[User] = new() { "777" };
        var clock = DateTime.UtcNow;
        host.Profiles.Now = () => clock;
        int n = 0;
        async Task<JsonElement?> Say(string who, string text, bool isBot = false)
        {
            clock = clock.AddSeconds(5);
            var channel = "p" + (++n);
            await fake.Push("MESSAGE_CREATE", new { id = "x" + n, guild_id = AriaIds.GuildId, channel_id = channel, content = text, author = new { id = who, bot = isBot }, mentions = Array.Empty<object>() });
            var path = $"/channels/{channel}/messages";
            await until(() => fake.Calls.Any(x => x.path == path), text.StartsWith('.') && !isBot ? 4000 : 250);
            var hit = fake.Calls.FirstOrDefault(x => x.path == path);
            return hit.path is null ? null : JsonDocument.Parse(hit.body).RootElement;
        }
        async Task<(int type, string body)> Press(string who, string custom, int type = 3, string value = "", int flags = 0)
        {
            var token = "pt" + (++n);
            var components = new[] { new { components = new[] { new { custom_id = "deger", value } } } };
            await fake.Push("INTERACTION_CREATE", new { id = "pi" + n, token, type, guild_id = AriaIds.GuildId, channel_id = "55", message = new { flags },
                member = new { user = new { id = who }, roles = Array.Empty<string>() }, data = new { custom_id = custom, components } });
            var path = $"/interactions/pi{n}/{token}/callback";
            await until(() => fake.Calls.Any(x => x.path == path), 4000);
            var hit = fake.Calls.FirstOrDefault(x => x.path == path);
            return hit.path is null ? (0, "") : (JsonDocument.Parse(hit.body).RootElement.GetProperty("type").GetInt32(), System.Text.RegularExpressions.Regex.Unescape(hit.body));
        }
        Profile P(string id) => host.Db.Read(d => d.Profiles.FirstOrDefault(p => p.UserId == id)) ?? new Profile();
        string Embed(JsonElement? e) => e?.GetProperty("embeds")[0].GetRawText() ?? "";
        string Buttons(JsonElement? e) => e?.GetProperty("components").GetRawText() ?? "";

        // Yardım menüsü
        var help = await Say(User, ".help");
        check(".help menü açıyor", Embed(help).Length > 0 && Buttons(help).Contains("help:profil:0:" + User));
        check("üyeye yönetici kategorisi gösterilmiyor", !Buttons(help).Contains("help:mod"));
        check("uygulanmamış kategoriler listede yok", !Profiles.Categories.Any(c => c.Title.Contains("Ekonomi") || c.Title.Contains("Müzik") || c.Title.Contains("Eğlence")));
        check("yöneticiye yönetici kategorisi gösteriliyor", Buttons(await Say(Owner, ".help")).Contains("help:mod:0:" + Owner));
        var page = await Press(User, $"help:profil:0:{User}");
        check("kategori sayfası açıklama ve örnek içeriyor", page.type == 7 && page.body.Contains(".profilduzenle") && page.body.Contains("Sayfa 1/2"));
        check("sayfalama", (await Press(User, $"help:profil:1:{User}")).body.Contains("Sayfa 2/2"));
        check("geri dönme", (await Press(User, $"help:home:0:{User}")).body.Contains("help:seviye"));
        check("başkasının menüsü kullanılamıyor", (await Press(FakeDiscord.Stranger, $"help:profil:0:{User}")).body.Contains("başkasına ait"));
        check("üye yönetici sayfasını zorla açamıyor", !(await Press(User, $"help:mod:0:{User}")).body.Contains("/arya ban"));
        var mod = await Press(Owner, $"help:mod:0:{Owner}");
        check("yönetici sayfası yalnızca yöneticiye görünür gönderiliyor", mod.type == 4 && mod.body.Contains("\"flags\":64"));
        foreach (var command in Profiles.Commands.Where(c => c.Name.StartsWith('.')))
            check("yardımdaki komut cevap veriyor: " + command.Name, await Say(User, command.Name) != null);

        // Profil düzenleme
        await Say(User, ".biyografi Merhaba dünya");
        await Say(User, ".baslik Gece Kuşu");
        await Say(User, ".renk yeşil");
        await Say(User, ".banner https://example.com/a.png");
        check("profil alanları kaydediliyor", P(User) is { Bio: "Merhaba dünya", Title: "Gece Kuşu", Color: 0x22C55E, Banner: "https://example.com/a.png" });
        var card = Embed(await Say(User, ".profil"));
        check("profil kartı kayıtlı bilgileri gösteriyor", card.Contains("a.png") && card.Contains("Gece Ku") && card.Contains("cdn.discordapp.com"));
        await Say(User, ".renk zurna"); await Say(User, ".banner http://example.com/a.png"); await Say(User, ".biyografi gel discord.gg/abc");
        check("hatalı değerler reddediliyor", P(User) is { Bio: "Merhaba dünya", Color: 0x22C55E, Banner: "https://example.com/a.png" });
        check("kullanım mesajı", (await Say(User, ".renk"))!.Value.GetProperty("content").GetString()!.StartsWith("Kullanım"));
        await Say(Owner, $".biyografi <@{User}>");
        check("komutla başkasının profili değişmiyor", P(User).Bio == "Merhaba dünya");
        check("başkasının düzenleme düğmesi çalışmıyor", (await Press(Owner, $"prof:biyografi:{User}")).body.Contains("başkasına ait")
              && (await Press(Owner, $"profm:biyografi:{User}", 5, "ele geçirildi")).body.Contains("başkasına ait") && P(User).Bio == "Merhaba dünya");
        check("kendi düzenleme penceresi açılıyor", (await Press(User, $"prof:biyografi:{User}")).type == 9);
        await Press(User, $"profm:biyografi:{User}", 5, "yeni biyografi");
        check("pencereden kaydediliyor", P(User).Bio == "yeni biyografi");
        check("veritabanında kalıcı", new Database(Path(host)).Read(d => d.Profiles.Any(p => p.UserId == User && p.Bio == "yeni biyografi")));

        // İstatistik ve XP
        var (beforeMessages, beforeXp) = (P(User).Messages, P(User).XpMessages);
        foreach (var k in Enumerable.Range(0, 3))
        {
            clock = clock.AddSeconds(-5);
            await Say(User, "selam " + k);
            await until(() => P(User).Messages == beforeMessages + k + 1, 4000);
        }
        check("mesajlar sayılıyor, spam XP getirmiyor", P(User).Messages == beforeMessages + 3 && P(User).XpMessages <= beforeXp + 1);
        int messages = P(User).Messages;
        await Say(User, "bot", isBot: true);
        check("bot mesajı sayılmıyor", P(User).Messages == messages);
        async Task Voice(object state, bool inside)
        {
            await fake.Push("VOICE_STATE_UPDATE", state);
            await until(() => host.Profiles.InVoice(User) == inside, 4000);
            await Task.Delay(50);
        }
        await Voice(new { guild_id = AriaIds.GuildId, user_id = User, channel_id = "900" }, true);
        clock = clock.AddMinutes(90);
        await Voice(new { guild_id = AriaIds.GuildId, user_id = User, channel_id = (string?)null }, false);
        check("ses süresi sayılıyor", await until(() => P(User).VoiceSeconds >= 5400, 3000));
        await Voice(new { guild_id = AriaIds.GuildId, user_id = User, channel_id = "900", self_deaf = true }, false);
        clock = clock.AddMinutes(30);
        await Voice(new { guild_id = AriaIds.GuildId, user_id = User, channel_id = (string?)null }, false);
        check("kulaklığı kapalıyken süre sayılmıyor", P(User).VoiceSeconds < 5500);
        check(".rank sıralıyor", Embed(await Say(User, ".rank")).Contains(User) && Embed(await Say(User, ".rank ses")).Contains("1 sa 30 dk"));
        check(".rozetler kazanılanı gösteriyor", Embed(await Say(User, ".rozetler")).Contains("Ses Dostu"));
        await Press(User, $"prof:temizle:{User}");
        check("temizleme istatistiği koruyor", P(User).Bio == "" && P(User).VoiceSeconds >= 5400);
        check("seviye formülü", new Profile { XpMessages = 27 }.Level == 2 && new Profile().Level == 0);
    }

    static string Path(ServerHost host) => System.IO.Path.Combine(host.DataDir, "aria-db.json");
}
