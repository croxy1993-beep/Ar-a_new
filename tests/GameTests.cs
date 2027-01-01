using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Aria.Server;

static class GameTests
{
    public static async Task Run(Action<string, bool> check, FakeDiscord fake, ServerHost host, Func<Func<bool>, int, Task<bool>> until)
    {
        const string A = FakeDiscord.Guest, B = FakeDiscord.Owner1, C = FakeDiscord.Stranger;
        var games = host.Games;
        var clock = DateTime.UtcNow.AddDays(1);
        host.Profiles.Now = () => clock;
        games.RoundTime = games.TabooTime = TimeSpan.FromSeconds(60);
        games.MemoryShow = TimeSpan.FromMilliseconds(200);
        games.ReflexDelay = () => TimeSpan.FromMilliseconds(700);
        int n = 0;

        Task Message(string who, string channel, string text)
        {
            clock = clock.AddSeconds(3);
            return fake.Push("MESSAGE_CREATE", new { id = "gm" + (++n), guild_id = AriaIds.GuildId, channel_id = channel, content = text, author = new { id = who }, mentions = Array.Empty<object>() });
        }
        List<string> Sent(string channel) => fake.Calls.Where(x => x.path.StartsWith($"/channels/{channel}/messages")).Select(x => Regex.Unescape(x.body)).ToList();
        Task<bool> Saw(string channel, string part) => until(() => Sent(channel).Any(x => x.Contains(part)), 5000);
        Games.Game G(string channel) => games.Current(channel)!;
        Profile P(string id) => host.Db.Read(d => d.Profiles.FirstOrDefault(p => p.UserId == id)) ?? new Profile();
        async Task<Games.Game> Start(string who, string channel, string command)
        {
            await Message(who, channel, command);
            await until(() => games.Current(channel) != null && Sent(channel).Count > 0, 5000);
            await Task.Delay(60);
            return G(channel);
        }
        async Task<string> Press(string who, string channel, string custom)
        {
            var token = "gt" + (++n);
            await fake.Push("INTERACTION_CREATE", new { id = "gi" + n, token, type = 3, guild_id = AriaIds.GuildId, channel_id = channel,
                member = new { user = new { id = who }, roles = Array.Empty<string>() }, data = new { custom_id = custom } });
            var path = $"/interactions/gi{n}/{token}/callback";
            await until(() => fake.Calls.Any(x => x.path == path), 5000);
            await Task.Delay(40);
            var hit = fake.Calls.FirstOrDefault(x => x.path == path);
            return hit.path is null ? "" : Regex.Unescape(hit.body);
        }

        check("soru havuzları tutarlı", GameData.Quiz.All(q => q.a.Length == 4 && q.a.Distinct().Count() == 4)
              && GameData.Emoji.Concat(GameData.Film).Concat(GameData.Song).All(x => x.a.Length > 0 && x.a.All(a => Games.Normalize(a).Length > 0)));
        await Message(A, "o1", ".oyunlar");
        check(".oyunlar listeliyor", await Saw("o1", ".sesoyunu"));

        // Bilgi yarışması, iki kanal aynı anda
        var q1 = await Start(A, "q1", ".bilgi");
        var q2 = await Start(B, "q2", ".bilgi");
        check("iki kanalda ayrı oturum", q1.Id != q2.Id && q1.Round == 1 && q2.Round == 1);
        await Message(B, "q1", ".bilgi");
        check("aynı kanalda ikinci oyun açılmıyor", await Saw("q1", "zaten bir oyun var"));
        check("başka kanalın düğmesi işlemiyor", (await Press(A, "q2", $"g:{q1.Id}:1:{q1.Correct}")).Contains("Bu oyun bitmiş"));
        var wrong = (q1.Correct + 1) % 4;
        check("yanlış cevap", (await Press(B, "q1", $"g:{q1.Id}:1:{wrong}")).Contains("Yanlış"));
        check("soru başına tek hak", (await Press(B, "q1", $"g:{q1.Id}:1:{q1.Correct}")).Contains("hakkını kullandın"));
        check("doğru cevap", (await Press(A, "q1", $"g:{q1.Id}:1:{q1.Correct}")).Contains("Doğru"));
        check("tur ilerliyor, diğer kanal etkilenmiyor", await until(() => q1.Round == 2, 3000) && q2.Round == 1 && q2.Score.Count == 0);
        check("eski turun düğmesi kapalı", (await Press(B, "q1", $"g:{q1.Id}:1:0")).Contains("Bu soru kapandı"));
        var before = P(A);
        var (points, wins) = (before.GamePoints, before.GameWins);
        for (int r = 2; r <= 5; r++)
        {
            await until(() => q1.Round == r && q1.Open, 3000);
            await Press(r == 3 ? B : A, "q1", $"g:{q1.Id}:{r}:{q1.Correct}");
        }
        check("5 tur sonunda kazanan açıklanıyor", await Saw("q1", "Kazanan") && games.Current("q1") is null);
        check("ödül ve galibiyet kaydediliyor", await until(() => P(A).GamePoints == points + 4 * Games.PointsPerRound + Games.WinBonus && P(A).GameWins == wins + 1, 3000));
        await Message(A, "q2", ".bitir");
        check("başkasının oyununu üye bitiremiyor", await Saw("q2", "yalnızca başlatan") && games.Current("q2") != null);
        await Message(B, "q2", ".bitir");
        check("başlatan bitirebiliyor", await until(() => games.Current("q2") is null, 3000));

        // Süre dolması
        games.RoundTime = TimeSpan.FromMilliseconds(150);
        await Start(A, "tf", ".dogruyanlis");
        check("cevap gelmezse süreyle 5 tur biter", await Saw("tf", "Oyun bitti") && games.Current("tf") is null && Sent("tf").Count(x => x.Contains("Bilen olmadı")) == 5);
        games.RoundTime = TimeSpan.FromSeconds(60);

        // Yazarak cevaplanan oyunlar
        var math = await Start(A, "m1", ".matematik");
        await Message(B, "m1", "sanırım bilmiyorum");
        await Message(B, "m1", math.Answers[0]);
        check("matematikte ilk doğru yazan puan alıyor", await until(() => math.Score.GetValueOrDefault(B) == 1 && math.Round == 2, 3000));
        var emoji = await Start(A, "e1", ".emoji");
        await Message(A, "e1", "  " + emoji.Answers[0].ToUpper(new System.Globalization.CultureInfo("tr-TR")) + "! ");
        check("büyük harf ve noktalama sorun olmuyor", await until(() => emoji.Score.GetValueOrDefault(A) == 1, 3000));
        check("türkçe harfsiz yazım kabul", Games.Normalize("Gökkuşağı") == Games.Normalize("gokkusagi"));
        foreach (var (cmd, ch) in new[] { (".film", "f1"), (".sarki", "s1") }) check(cmd + " başlıyor", (await Start(A, ch, cmd)).Answers.Length > 0);

        // Kelime zinciri
        var chain = await Start(A, "z1", ".zincir");
        var letter = Games.NextLetter(chain.Word).ToString();
        await Message(A, "z1", "xq" + letter);
        await Message(A, "z1", letter + "aaa");
        check("zincir kelime kabul ediyor", await until(() => chain.Word == letter + "aaa" && chain.Score.GetValueOrDefault(A) == 1, 3000));
        await Message(A, "z1", "abba");
        await Task.Delay(120);
        check("aynı kişi art arda yazamıyor", chain.Word == letter + "aaa");
        await Message(B, "z1", "abba");
        check("sıradaki harfle devam", await until(() => chain.Word == "abba", 3000));
        await Message(A, "z1", "abba");
        check("kullanılan kelime reddediliyor", await Saw("z1", "kullanıldı"));
        check("ğ ile bitince önceki harf", Games.NextLetter("dağ") == 'a');

        // Refleks
        var reflex = await Start(A, "r1", ".refleks");
        check("erken basan eleniyor", (await Press(B, "r1", $"g:{reflex.Id}:1:bas")).Contains("Erken"));
        await until(() => reflex.Open, 4000);
        check("elenen sonradan kazanamıyor", (await Press(B, "r1", $"g:{reflex.Id}:1:bas")).Contains("elendin"));
        check("yeşilden sonra ilk basan kazanıyor", (await Press(A, "r1", $"g:{reflex.Id}:1:bas")).Contains("ms") && await Saw("r1", "ilk bastı"));

        // Hafıza
        var mem = await Start(A, "h1", ".hafiza");
        await until(() => mem.Open, 4000);
        check("yanlış sıra eleniyor", (await Press(B, "h1", $"g:{mem.Id}:1:{(mem.Sequence[0] + 1) % 4}")).Contains("Yanlış"));
        foreach (var x in mem.Sequence) await Press(A, "h1", $"g:{mem.Id}:1:{x}");
        check("sırayı tamamlayan kazanıyor", await Saw("h1", "ilk tamamladı"));

        // Taş kâğıt makas
        var bot = await Start(A, "t1", ".tkm");
        check("başkası oynayamıyor", (await Press(B, "t1", $"g:{bot.Id}:1:0")).Contains("sana ait değil"));
        await Press(A, "t1", $"g:{bot.Id}:1:0");
        check("bota karşı sonuç", await Saw("t1", "ARIA") && games.Current("t1") is null);
        var pvp = await Start(A, "t2", $".tkm <@{B}>");
        await Press(A, "t2", $"g:{pvp.Id}:1:1");
        check("iki kişi de seçmeden açıklanmıyor", games.Current("t2") != null);
        await Press(B, "t2", $"g:{pvp.Id}:1:0");
        check("kâğıt taşı yener", await Saw("t2", $"<@{A}> kazandı"));

        // Düello
        var duel = await Start(A, "d1", $".duello <@{B}>");
        check("daveti yalnızca çağrılan kabul eder", (await Press(C, "d1", $"g:{duel.Id}:0:kabul")).Contains("yalnızca"));
        await Press(B, "d1", $"g:{duel.Id}:0:kabul");
        await until(() => duel.Round == 1, 3000);
        check("düelloya dışarıdan cevap verilemiyor", (await Press(C, "d1", $"g:{duel.Id}:1:{duel.Correct}")).Contains("katılmadın"));
        await Message(A, "d2", ".duello");
        check("eksik düello komutu kullanım gösteriyor", await Saw("d2", "Kullanım"));

        // Takım yarışması
        var team = await Start(A, "tk", ".takimyarisi");
        await Press(B, "tk", $"g:{team.Id}:0:katil");
        check("yalnızca başlatan başlatır", (await Press(B, "tk", $"g:{team.Id}:0:basla")).Contains("Yalnızca"));
        await Press(A, "tk", $"g:{team.Id}:0:basla");
        check("iki takım kuruluyor", await until(() => team.Round == 1, 3000) && team.TeamA.Count == 1 && team.TeamB.Count == 1);
        for (int r = 1; r <= 5; r++) { await until(() => team.Round == r && team.Open, 3000); await Press(A, "tk", $"g:{team.Id}:{r}:{team.Correct}"); }
        check("kazanan takım açıklanıyor", await Saw("tk", "Kazanan: Takım"));

        // Ses oyunları
        await Message(A, "v1", ".sesoyunu");
        check("ses kanalında değilken başlamıyor", await Saw("v1", "en az 2 kişi"));
        foreach (var u in new[] { A, B }) await fake.Push("VOICE_STATE_UPDATE", new { guild_id = AriaIds.GuildId, user_id = u, channel_id = "900" });
        await until(() => host.Profiles.MembersOf("900").Count == 2, 3000);
        var voice = await Start(A, "v2", ".sesoyunu");
        var narrator = voice.LastUser;
        var listener = narrator == A ? B : A;
        check("kelimeyi yalnızca anlatıcı görüyor", (await Press(listener, "v2", $"g:{voice.Id}:1:goster")).Contains("yalnızca anlatıcıya")
              && (await Press(narrator, "v2", $"g:{voice.Id}:1:goster")) is var shown && shown.Contains(voice.Word) && shown.Contains("\"flags\":64"));
        var word = voice.Word;
        await Press(narrator, "v2", $"g:{voice.Id}:1:bildi");
        check("bilinince yeni kelime", voice.Word != word && voice.Score[narrator] == 1);
        await Message(A, "v3", ".takimkur");
        check(".takimkur sesteki kişileri bölüyor", await Saw("v3", "Takım B"));
        await Message(A, "n1", ".neoynasak Satranç, Tavla");
        check(".neoynasak listeden seçiyor", await until(() => Sent("n1").Any(x => x.Contains("Satranç") || x.Contains("Tavla")), 3000));

        // Günlük XP sınırı
        host.Profiles.Edit(A, p => { p.GameDay = clock.ToString("yyyy-MM-dd"); p.GameToday = Games.DailyXpCap - 5; });
        var capped = P(A).GamePoints;
        var last = await Start(A, "cap", ".hafiza");
        await until(() => last.Open, 4000);
        foreach (var x in last.Sequence) await Press(A, "cap", $"g:{last.Id}:1:{x}");
        check("oyundan günlük XP sınırı", await until(() => P(A).GamePoints == capped + 5, 3000));
        await Message(B, "sk", ".skor");
        check(".skor sıralıyor", await Saw("sk", "Oyun sıralaması"));
    }
}
