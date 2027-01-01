using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Aria.Server;

/// <summary>Mini oyunlar. Her kanalda aynı anda bir oyun; her oyunun kendi kimliği, turu, süresi ve skoru var.</summary>
public sealed class Games
{
    public const int Rounds = 5, PointsPerRound = 10, WinBonus = 25, DailyXpCap = 300;
    public TimeSpan RoundTime = TimeSpan.FromSeconds(30);
    public TimeSpan TabooTime = TimeSpan.FromSeconds(75);
    public TimeSpan MemoryShow = TimeSpan.FromSeconds(4);
    public Func<TimeSpan> ReflexDelay = () => TimeSpan.FromMilliseconds(Random.Shared.Next(2000, 5000));

    public sealed class Game
    {
        public string Id = "", Channel = "", Starter = "", Kind = "", Message = "";
        public int Round, Total = Rounds, Correct;
        public bool Done, Open, Started;
        public readonly Dictionary<string, int> Score = new();
        public readonly HashSet<string> Tried = new(), Used = new();
        public readonly List<string> Players = new(), TeamA = new(), TeamB = new();
        public string[] Options = Array.Empty<string>(), Answers = Array.Empty<string>();
        public string Prompt = "", Word = "", LastUser = "";
        public readonly Dictionary<string, string> Choice = new();
        public readonly Dictionary<string, int> Progress = new();
        public int[] Sequence = Array.Empty<int>();
        public DateTime GoAt;
        public readonly List<int> Deck = new();
        internal readonly SemaphoreSlim Gate = new(1, 1);
    }

    readonly DiscordApi _api;
    readonly Database _db;
    readonly Profiles _profiles;
    readonly Action<string> _log;
    readonly Dictionary<string, Game> _games = new(); // kanal -> oyun
    int _next;

    public Games(DiscordApi api, Database db, Profiles profiles, Action<string> log) { _api = api; _db = db; _profiles = profiles; _log = log; }

    public Game? Current(string channel) { lock (_games) return _games.GetValueOrDefault(channel); }

    static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static readonly object Silent = new { parse = Array.Empty<string>() };
    static readonly string[] Fruit = { "🍎", "🍌", "🍇", "🍉" };

    public static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.Trim().ToLower(new CultureInfo("tr-TR")))
        {
            var x = c switch { 'ı' => 'i', 'ş' => 's', 'ç' => 'c', 'ğ' => 'g', 'ü' => 'u', 'ö' => 'o', 'â' => 'a', '-' => ' ', _ => c };
            if (char.IsLetterOrDigit(x)) sb.Append(x);
            else if (x == ' ' && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    // ---- Discord yardımcıları ----
    static object Button(string label, string id, int style = 2) => new { type = 2, style, label, custom_id = id };
    static object[] Rows(IEnumerable<object> buttons) => buttons.Chunk(4).Select(c => (object)new { type = 1, components = c }).ToArray();

    async Task<string> Post(string channel, string content, object[]? components = null)
    {
        var r = await _api.SendAsync(HttpMethod.Post, $"/channels/{channel}/messages", new { content, components = components ?? Array.Empty<object>(), allowed_mentions = Silent });
        return r.ValueKind == JsonValueKind.Object ? S(r, "id") : "";
    }
    Task Change(Game g, string content, object[] components)
        => g.Message.Length == 0 ? Task.CompletedTask : _api.SendAsync(HttpMethod.Patch, $"/channels/{g.Channel}/messages/{g.Message}", new { content, components, allowed_mentions = Silent });

    /// <summary>Süre dolunca: tur hâlâ aynıysa verilen işi yapar.</summary>
    void After(Game g, TimeSpan delay, Func<Task> action)
    {
        int round = g.Round;
        _ = Task.Run(async () =>
        {
            await Task.Delay(delay);
            await g.Gate.WaitAsync();
            try { if (!g.Done && g.Round == round) await action(); }
            catch (Exception ex) { _log("Oyun hatası: " + ex.Message); Drop(g); }
            finally { g.Gate.Release(); }
        });
    }

    void Drop(Game g)
    {
        g.Done = true;
        lock (_games) if (_games.GetValueOrDefault(g.Channel) == g) _games.Remove(g.Channel);
    }

    // ---- Komutlar ----
    public async Task CommandAsync(JsonElement m, string command, string arg)
    {
        var channel = S(m, "channel_id");
        var user = S(m.GetProperty("author"), "id");
        var mention = Regex.Match(arg, @"<@!?(\d+)>");
        var other = mention.Success ? mention.Groups[1].Value : "";

        switch (command)
        {
            case ".oyunlar":
                await Post(channel, "**Oyunlar**\n" + string.Join("\n", Profiles.Commands.Where(c => c.Category == "oyun" && c.Name != ".oyunlar").Select(c => $"`{c.Usage}` — {c.Text}")));
                return;
            case ".skor":
            {
                var top = _db.Read(d => d.Profiles.Where(p => p.GamePoints > 0).OrderByDescending(p => p.GamePoints).Take(10).ToList());
                await Post(channel, top.Count == 0 ? "Henüz oyun puanı yok." : "**Oyun sıralaması**\n" + string.Join("\n", top.Select((p, i) => $"**{i + 1}.** <@{p.UserId}> — {p.GamePoints} puan, {p.GameWins} galibiyet")));
                return;
            }
            case ".bitir":
            {
                var running = Current(channel);
                if (running is null) await Post(channel, "Bu kanalda oyun yok.");
                else if (running.Starter != user && !AriaIds.Owners.Contains(user)) await Post(channel, "Oyunu yalnızca başlatan ya da bir yönetici bitirebilir.");
                else
                {
                    await running.Gate.WaitAsync();
                    try { if (!running.Done) await FinishAsync(running, "Oyun bitirildi."); }
                    finally { running.Gate.Release(); }
                }
                return;
            }
            case ".neoynasak":
            {
                var list = arg.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (list.Length < 2) list = new[] { "Valorant", "CS2", "Minecraft", "Rocket League", "R.E.P.O.", "GTA Online", "Fortnite", "Among Us" };
                await Post(channel, $"🎲 Bence: **{list[Random.Shared.Next(list.Length)]}**" + (arg.Contains(',') ? "" : "\nKendi listen için: `.neoynasak oyun1, oyun2, oyun3`"));
                return;
            }
            case ".takimkur":
            {
                var voice = _profiles.ChannelOf(user);
                var people = voice is null ? new List<string>() : _profiles.MembersOf(voice);
                if (people.Count < 2) { await Post(channel, "Bir ses kanalında en az 2 kişi olun, sonra `.takimkur` yaz."); return; }
                var mixed = people.OrderBy(_ => Random.Shared.Next()).ToList();
                var half = (mixed.Count + 1) / 2;
                await Post(channel, $"**Takım A:** {string.Join(" ", mixed.Take(half).Select(x => $"<@{x}>"))}\n**Takım B:** {string.Join(" ", mixed.Skip(half).Select(x => $"<@{x}>"))}");
                return;
            }
        }

        if (command == ".duello" && (other.Length == 0 || other == user || other == AriaIds.ClientId)) { await Post(channel, "Kullanım: `.duello @kişi` (kendin ve bot olmaz)."); return; }
        if (command == ".tkm" && other == user) other = "";
        var kind = command[1..];
        if (kind == "sesoyunu")
        {
            var voice = _profiles.ChannelOf(user);
            if (voice is null || _profiles.MembersOf(voice).Count < 2) { await Post(channel, "Ses oyunu için bir ses kanalında en az 2 kişi olun."); return; }
        }

        var g = new Game { Channel = channel, Starter = user, Kind = kind };
        lock (_games)
        {
            if (_games.ContainsKey(channel)) g = null!;
            else { g.Id = (++_next).ToString(); _games[channel] = g; }
        }
        if (g is null) { await Post(channel, "Bu kanalda zaten bir oyun var. Bitmesini bekle ya da `.bitir` yaz."); return; }

        await g.Gate.WaitAsync();
        try
        {
            switch (kind)
            {
                case "tkm":
                    g.Players.Add(user);
                    if (other.Length > 0 && other != AriaIds.ClientId) g.Players.Add(other);
                    g.Round = 1;
                    await Post(channel, g.Players.Count == 2 ? $"✊✋✌️ <@{user}> vs <@{other}> — ikiniz de seçin." : $"✊✋✌️ <@{user}> bana karşı! Seç:",
                        Rows(new[] { "✊ Taş", "✋ Kâğıt", "✌️ Makas" }.Select((t, i) => Button(t, $"g:{g.Id}:1:{i}", 1))));
                    After(g, RoundTime, async () => { await Post(channel, "⏱️ Süre doldu, oyun iptal."); Drop(g); });
                    break;
                case "duello":
                    g.Players.Add(user); g.Players.Add(other);
                    await Post(channel, $"⚔️ <@{user}>, <@{other}> ile düello istiyor. <@{other}>, kabul ediyor musun?", Rows(new[] { Button("Kabul et", $"g:{g.Id}:0:kabul", 3), Button("Reddet", $"g:{g.Id}:0:red", 4) }));
                    After(g, RoundTime, async () => { await Post(channel, "⏱️ Düello daveti süresi doldu."); Drop(g); });
                    break;
                case "takimyarisi":
                    g.Players.Add(user);
                    g.Message = await Post(channel, Lobby(g), LobbyButtons(g));
                    After(g, RoundTime + RoundTime, async () => { await Post(channel, "⏱️ Takım yarışması başlamadan süre doldu."); Drop(g); });
                    break;
                case "refleks":
                    g.Round = 1;
                    g.Message = await Post(channel, "⏳ Bekle… düğme yeşil olunca bas. Erken basan elenir.", Rows(new[] { Button("Bekle…", $"g:{g.Id}:1:bas", 2) }));
                    After(g, ReflexDelay(), async () =>
                    {
                        g.Open = true; g.GoAt = DateTime.UtcNow;
                        await Change(g, "🟢 **BAS!**", Rows(new[] { Button("BAS", $"g:{g.Id}:1:bas", 3) }));
                        After(g, RoundTime, async () => { await Post(channel, "⏱️ Kimse basmadı."); Drop(g); });
                    });
                    break;
                case "hafiza":
                    g.Round = 1;
                    g.Sequence = Enumerable.Range(0, 5).Select(_ => Random.Shared.Next(Fruit.Length)).ToArray();
                    g.Message = await Post(channel, "🧠 Sırayı aklında tut:\n# " + string.Join(" ", g.Sequence.Select(i => Fruit[i])));
                    After(g, MemoryShow, async () =>
                    {
                        g.Open = true;
                        await Change(g, "🧠 Aynı sırayla bas! İlk tamamlayan kazanır.", Rows(Fruit.Select((f, i) => Button(f, $"g:{g.Id}:1:{i}"))));
                        After(g, RoundTime, async () => { await Post(channel, "⏱️ Süre doldu. Sıra: " + string.Join(" ", g.Sequence.Select(i => Fruit[i]))); Drop(g); });
                    });
                    break;
                case "zincir":
                    g.Word = GameData.ChainStarts[Random.Shared.Next(GameData.ChainStarts.Length)];
                    g.Used.Add(Normalize(g.Word));
                    g.Round = 1; g.Open = true;
                    await Post(channel, $"🔗 **Kelime zinciri** — ilk kelime: **{g.Word}**\nSon harfiyle başlayan bir kelime yaz (**{NextLetter(g.Word)}**). {RoundTime.TotalSeconds:0} saniye sessizlikte biter.");
                    ChainTimer(g);
                    break;
                case "sesoyunu":
                {
                    var voice = _profiles.ChannelOf(user)!;
                    var people = _profiles.MembersOf(voice);
                    g.LastUser = people[Random.Shared.Next(people.Count)];
                    g.Round = 1; g.Open = true;
                    var card = GameData.Taboo[Random.Shared.Next(GameData.Taboo.Length)];
                    g.Word = card.word; g.Prompt = card.banned;
                    await Post(channel, $"🎙️ **Sesli anlatım** — anlatıcı: <@{g.LastUser}>\nYasaklı kelimeleri söylemeden sesli kanalda anlat. Bilinince anlatıcı ✔ basar. Süre: {TabooTime.TotalSeconds:0} sn.",
                        Rows(new[] { Button("Kelimemi göster", $"g:{g.Id}:1:goster", 1), Button("✔ Bildiler", $"g:{g.Id}:1:bildi", 3), Button("Pas", $"g:{g.Id}:1:pas") }));
                    After(g, TabooTime, () => FinishAsync(g, "⏱️ Süre doldu!"));
                    break;
                }
                default:
                    await NextRoundAsync(g);
                    break;
            }
        }
        catch { Drop(g); throw; }
        finally { g.Gate.Release(); }
    }

    static string Lobby(Game g) => $"👥 **Takım yarışması** — katılanlar ({g.Players.Count}): {string.Join(" ", g.Players.Select(p => $"<@{p}>"))}";
    static object[] LobbyButtons(Game g) => Rows(new[] { Button("Katıl", $"g:{g.Id}:0:katil", 1), Button("Başlat", $"g:{g.Id}:0:basla", 3) });

    // ---- Turlar ----
    int Pick(Game g, int count)
    {
        if (g.Deck.Count == 0) g.Deck.AddRange(Enumerable.Range(0, count).OrderBy(_ => Random.Shared.Next()));
        var x = g.Deck[0]; g.Deck.RemoveAt(0); return x;
    }

    async Task NextRoundAsync(Game g)
    {
        if (g.Round >= g.Total) { await FinishAsync(g, "Oyun bitti!"); return; }
        g.Round++; g.Tried.Clear(); g.Open = true;
        var head = $"**Soru {g.Round}/{g.Total}** ({RoundTime.TotalSeconds:0} sn)\n";
        if (g.Kind is "bilgi" or "duello" or "takimyarisi")
        {
            var (q, a) = GameData.Quiz[Pick(g, GameData.Quiz.Length)];
            g.Options = a.OrderBy(_ => Random.Shared.Next()).ToArray();
            g.Correct = Array.IndexOf(g.Options, a[0]);
            g.Prompt = q;
            await Post(g.Channel, head + q, Rows(g.Options.Select((o, i) => Button(o, $"g:{g.Id}:{g.Round}:{i}", 1))));
        }
        else if (g.Kind == "dogruyanlis")
        {
            var (s, yes) = GameData.TrueFalse[Pick(g, GameData.TrueFalse.Length)];
            g.Options = new[] { "Doğru", "Yanlış" }; g.Correct = yes ? 0 : 1; g.Prompt = s;
            await Post(g.Channel, head + s, Rows(new[] { Button("Doğru", $"g:{g.Id}:{g.Round}:0", 3), Button("Yanlış", $"g:{g.Id}:{g.Round}:1", 4) }));
        }
        else if (g.Kind == "matematik")
        {
            int a = Random.Shared.Next(3, 40), b = Random.Shared.Next(3, 20), op = Random.Shared.Next(3);
            if (op == 2) { a = Random.Shared.Next(3, 13); b = Random.Shared.Next(3, 13); }
            var value = op == 0 ? a + b : op == 1 ? a - b : a * b;
            g.Prompt = $"{a} {(op == 0 ? "+" : op == 1 ? "−" : "×")} {b} = ?";
            g.Answers = new[] { value.ToString() };
            await Post(g.Channel, head + $"🔢 {g.Prompt}  (cevabı yaz)");
        }
        else
        {
            var deck = g.Kind == "emoji" ? GameData.Emoji : g.Kind == "film" ? GameData.Film : GameData.Song;
            var (clue, answers) = deck[Pick(g, deck.Length)];
            g.Answers = answers; g.Prompt = clue;
            var what = g.Kind == "emoji" ? "Bu ne?" : g.Kind == "film" ? "Hangi film / dizi?" : "Hangi şarkı?";
            await Post(g.Channel, head + $"{what}  {clue}  (cevabı yaz)");
        }
        After(g, RoundTime, () => EndRoundAsync(g, null));
    }

    string Answer(Game g) => g.Kind is "bilgi" or "duello" or "takimyarisi" or "dogruyanlis" ? g.Options[g.Correct] : g.Answers[0];

    async Task EndRoundAsync(Game g, string? winner)
    {
        g.Open = false;
        if (winner != null) g.Score[winner] = g.Score.GetValueOrDefault(winner) + 1;
        await Post(g.Channel, winner is null ? $"⏱️ Bilen olmadı. Cevap: **{Answer(g)}**" : $"✅ <@{winner}> bildi! Cevap: **{Answer(g)}**");
        await NextRoundAsync(g);
    }

    async Task FinishAsync(Game g, string head)
    {
        Drop(g);
        var ranking = g.Score.OrderByDescending(x => x.Value).ToList();
        var text = new StringBuilder(head);
        if (g.Kind == "takimyarisi" && g.TeamA.Count > 0)
        {
            int a = g.TeamA.Sum(p => g.Score.GetValueOrDefault(p)), b = g.TeamB.Sum(p => g.Score.GetValueOrDefault(p));
            text.Append($"\nTakım A **{a}** — **{b}** Takım B\n" + (a == b ? "Berabere!" : $"🏆 Kazanan: Takım {(a > b ? "A" : "B")}"));
            var winners = a == b ? new List<string>() : a > b ? g.TeamA : g.TeamB;
            foreach (var p in g.TeamA.Concat(g.TeamB)) Reward(p, g.Score.GetValueOrDefault(p) * PointsPerRound + (winners.Contains(p) ? WinBonus : 0), winners.Contains(p));
        }
        else if (ranking.Count > 0)
        {
            var best = ranking[0].Value;
            // Tek başına oynanan oyunda galibiyet sayılmaz.
            bool contest = g.Score.Count > 1 || g.Players.Count > 1;
            var winners = ranking.Where(x => x.Value == best).Select(x => x.Key).ToList();
            text.Append("\n" + string.Join("\n", ranking.Take(10).Select((x, i) => $"**{i + 1}.** <@{x.Key}> — {x.Value}")));
            if (contest) text.Append($"\n🏆 {(winners.Count == 1 ? "Kazanan" : "Kazananlar")}: {string.Join(" ", winners.Select(x => $"<@{x}>"))} (+{WinBonus} XP)");
            foreach (var (p, score) in ranking) Reward(p, score * PointsPerRound + (contest && winners.Contains(p) ? WinBonus : 0), contest && winners.Contains(p));
        }
        await Post(g.Channel, text.ToString());
    }

    void Reward(string user, int points, bool win) => _profiles.Edit(user, p =>
    {
        var today = _profiles.Now().ToString("yyyy-MM-dd");
        if (p.GameDay != today) { p.GameDay = today; p.GameToday = 0; }
        var granted = Math.Clamp(points, 0, DailyXpCap - p.GameToday);
        p.GameToday += granted;
        p.GamePoints += granted;
        if (win) p.GameWins++;
    });

    // ---- Kelime zinciri ----
    public static char NextLetter(string word)
    {
        var w = word.Trim().ToLower(new CultureInfo("tr-TR"));
        for (int i = w.Length - 1; i >= 0; i--) if (w[i] != 'ğ') return w[i];
        return w[^1];
    }
    void ChainTimer(Game g) => After(g, RoundTime, () => FinishAsync(g, $"⏱️ Zincir koptu! Uzunluk: {g.Used.Count}"));

    // ---- Yazılan cevaplar ----
    public async Task AnswerAsync(JsonElement m)
    {
        if (S(m, "guild_id") != AriaIds.GuildId || !m.TryGetProperty("author", out var author) || (author.TryGetProperty("bot", out var bot) && bot.ValueKind == JsonValueKind.True)) return;
        var g = Current(S(m, "channel_id"));
        if (g is null) return;
        var user = S(author, "id");
        var raw = S(m, "content").Trim();
        if (raw.Length == 0 || raw.StartsWith('.') || raw.Length > 60) return;

        await g.Gate.WaitAsync();
        try
        {
            if (g.Done || !g.Open) return;
            if (g.Kind is "emoji" or "film" or "sarki" or "matematik")
            {
                var said = Normalize(raw);
                if (g.Kind == "matematik") said = raw.Replace(" ", "").Replace('−', '-');
                if (g.Answers.Any(a => (g.Kind == "matematik" ? a : Normalize(a)) == said)) await EndRoundAsync(g, user);
            }
            else if (g.Kind == "zincir")
            {
                if (!Regex.IsMatch(raw, @"^\p{L}{2,}$")) return; // cümle: sohbet sayılır
                var word = raw.ToLower(new CultureInfo("tr-TR"));
                if (word[0] != NextLetter(g.Word) || user == g.LastUser) return;
                if (!g.Used.Add(Normalize(word))) { await Post(g.Channel, $"**{word}** kullanıldı, başka kelime."); return; }
                g.Word = word; g.LastUser = user; g.Round++;
                g.Score[user] = g.Score.GetValueOrDefault(user) + 1;
                await Post(g.Channel, $"✔ **{word}** → sıradaki harf **{NextLetter(word)}**");
                ChainTimer(g);
            }
        }
        finally { g.Gate.Release(); }
    }

    // ---- Düğmeler ----
    public async Task InteractionAsync(JsonElement i)
    {
        if (S(i, "guild_id") != AriaIds.GuildId || !i.TryGetProperty("member", out var member)) return;
        var user = S(member.GetProperty("user"), "id");
        var parts = S(i.GetProperty("data"), "custom_id").Split(':');
        Task Private(string content) => _api.SendAsync(HttpMethod.Post, $"/interactions/{S(i, "id")}/{S(i, "token")}/callback", new { type = 4, data = new { content, flags = 64, allowed_mentions = Silent } });
        if (parts.Length != 4) return;

        var g = Current(S(i, "channel_id"));
        if (g is null || g.Id != parts[1]) { await Private("Bu oyun bitmiş."); return; }

        await g.Gate.WaitAsync();
        try
        {
            if (g.Done || parts[2] != g.Round.ToString()) { await Private("Bu soru kapandı."); return; }
            var value = parts[3];
            switch (g.Kind)
            {
                case "tkm":
                {
                    if (!g.Players.Contains(user)) { await Private("Bu oyun sana ait değil."); return; }
                    if (!g.Choice.TryAdd(user, value)) { await Private("Seçimini yaptın."); return; }
                    var names = new[] { "✊ Taş", "✋ Kâğıt", "✌️ Makas" };
                    await Private("Seçimin: " + names[int.Parse(value)]);
                    if (g.Choice.Count < g.Players.Count) return;
                    int mine = int.Parse(g.Choice[g.Players[0]]);
                    var rival = g.Players.Count == 2 ? g.Players[1] : "";
                    int theirs = rival.Length > 0 ? int.Parse(g.Choice[rival]) : Random.Shared.Next(3);
                    int result = (mine - theirs + 3) % 3; // 1: ilk oyuncu, 2: rakip
                    var line = $"<@{g.Players[0]}> {names[mine]} — {names[theirs]} {(rival.Length > 0 ? $"<@{rival}>" : "ARIA")}\n";
                    if (result == 0) line += "Berabere!";
                    else if (rival.Length == 0) line += result == 1 ? "🏆 Beni yendin!" : "Ben kazandım 😎";
                    else
                    {
                        var winner = result == 1 ? g.Players[0] : rival;
                        line += $"🏆 <@{winner}> kazandı!";
                        Reward(winner, WinBonus, true);
                    }
                    Drop(g);
                    await Post(g.Channel, line);
                    return;
                }
                case "duello" when g.Round == 0:
                    if (user != g.Players[1]) { await Private("Daveti yalnızca çağrılan kişi yanıtlayabilir."); return; }
                    if (value == "red") { Drop(g); await Private("Reddettin."); await Post(g.Channel, "Düello reddedildi."); return; }
                    await Private("Düello başlıyor!");
                    await NextRoundAsync(g);
                    return;
                case "takimyarisi" when g.Round == 0:
                    if (value == "katil")
                    {
                        if (g.Players.Contains(user)) { await Private("Zaten katıldın."); return; }
                        if (g.Players.Count >= 20) { await Private("Takımlar dolu."); return; }
                        g.Players.Add(user);
                        await Private("Katıldın.");
                        await Change(g, Lobby(g), LobbyButtons(g));
                        return;
                    }
                    if (user != g.Starter) { await Private("Yalnızca başlatan kişi başlatabilir."); return; }
                    if (g.Players.Count < 2) { await Private("En az 2 kişi gerekli."); return; }
                    var mixed = g.Players.OrderBy(_ => Random.Shared.Next()).ToList();
                    g.TeamA.AddRange(mixed.Where((_, n) => n % 2 == 0)); g.TeamB.AddRange(mixed.Where((_, n) => n % 2 == 1));
                    await Private("Başlıyor!");
                    await Post(g.Channel, $"**Takım A:** {string.Join(" ", g.TeamA.Select(p => $"<@{p}>"))}\n**Takım B:** {string.Join(" ", g.TeamB.Select(p => $"<@{p}>"))}");
                    await NextRoundAsync(g);
                    return;
                case "bilgi" or "dogruyanlis" or "duello" or "takimyarisi":
                    if (g.Kind is "duello" or "takimyarisi" && !g.Players.Contains(user)) { await Private("Bu oyuna katılmadın."); return; }
                    if (!g.Open) { await Private("Bu soru kapandı."); return; }
                    if (!g.Tried.Add(user)) { await Private("Bu soruda hakkını kullandın."); return; }
                    if (value == g.Correct.ToString()) { await Private("✅ Doğru!"); await EndRoundAsync(g, user); }
                    else
                    {
                        await Private("❌ Yanlış.");
                        if (g.Kind == "duello" && g.Tried.Count == 2) await EndRoundAsync(g, null);
                    }
                    return;
                case "refleks":
                    if (!g.Open) { g.Tried.Add(user); await Private("Erken bastın, elendin."); return; }
                    if (g.Tried.Contains(user)) { await Private("Erken bastığın için elendin."); return; }
                    var ms = (int)(DateTime.UtcNow - g.GoAt).TotalMilliseconds;
                    Drop(g);
                    await Private($"{ms} ms!");
                    Reward(user, PointsPerRound, false);
                    await Change(g, $"⚡ <@{user}> ilk bastı: **{ms} ms**", Array.Empty<object>());
                    return;
                case "hafiza":
                {
                    if (!g.Open) { await Private("Henüz başlamadı."); return; }
                    if (g.Tried.Contains(user)) { await Private("Sırayı bozdun, bu tur bitti senin için."); return; }
                    int at = g.Progress.GetValueOrDefault(user);
                    if (int.Parse(value) != g.Sequence[at]) { g.Tried.Add(user); await Private("❌ Yanlış sıra, elendin."); return; }
                    g.Progress[user] = ++at;
                    await Private($"✔ {at}/{g.Sequence.Length}");
                    if (at < g.Sequence.Length) return;
                    Drop(g);
                    Reward(user, WinBonus, g.Progress.Count > 1);
                    await Post(g.Channel, $"🧠 <@{user}> sırayı ilk tamamladı!");
                    return;
                }
                case "sesoyunu":
                {
                    if (user != g.LastUser) { await Private("Bu düğmeler yalnızca anlatıcıya ait."); return; }
                    if (value == "goster") { await Private($"Kelimen: **{g.Word}**\nSöyleme: {g.Prompt}"); return; }
                    if (value == "bildi") { g.Score[user] = g.Score.GetValueOrDefault(user) + 1; await Post(g.Channel, $"✔ **{g.Word}** bilindi!"); }
                    var card = GameData.Taboo[Random.Shared.Next(GameData.Taboo.Length)];
                    for (int t = 0; t < 10 && card.word == g.Word; t++) card = GameData.Taboo[Random.Shared.Next(GameData.Taboo.Length)];
                    g.Word = card.word; g.Prompt = card.banned;
                    await Private($"Yeni kelimen: **{g.Word}**\nSöyleme: {g.Prompt}");
                    return;
                }
            }
        }
        catch (Exception ex) { _log("Oyun hatası: " + ex.Message); Drop(g); }
        finally { g.Gate.Release(); }
    }
}
