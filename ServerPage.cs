using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Aria.Server;

namespace Aria;

/// <summary>Sunucu Yönetimi sayfası. Buradaki her istek sunucuda ayrıca yönetici denetiminden geçer.</summary>
public sealed class ServerPage : UserControl
{
    public enum Tab { Members, Roles, Bot, Invite, Log }

    readonly Dictionary<Tab, Button> _tabs = new();
    readonly ContentControl _body = new();
    readonly WrapPanel _stats = new() { Margin = new Thickness(0, 4, 0, 6) };
    readonly TextBlock _status = Ui.Label("", 12.5, "#C9A6F5");
    Tab _tab;
    int _load; // eski yanıtlar yeni sekmenin üzerine yazmasın

    public ServerPage()
    {
        var root = new DockPanel();
        var top = new StackPanel();
        top.Children.Add(Ui.Label("Sunucu Yönetimi", 23, "#F7F2FF"));
        top.Children.Add(_stats);
        top.Children.Add(_status);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var bar = new StackPanel { Width = 176, Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(bar, Dock.Left);
        foreach (var (tab, title) in new[] { (Tab.Members, "Üyeler"), (Tab.Roles, "Rollere ARIA İzni"), (Tab.Bot, "Bot Kontrolü"), (Tab.Invite, "Davet Bağlantıları"), (Tab.Log, "İşlem Geçmişi") })
        {
            var t = tab;
            _tabs[t] = Ui.Button(title, () => Open(t));
            bar.Children.Add(_tabs[t]);
        }
        root.Children.Add(bar);
        root.Children.Add(_body);
        Content = root;
    }

    public void Open(Tab tab)
    {
        _tab = tab;
        foreach (var (t, b) in _tabs) b.Style = Ui.Style(t == tab ? "ABtn" : "AGhost");
        _status.Text = "";
        _ = StatsAsync();
        _ = ShowAsync();
    }

    /// <summary>Üstteki özet kutuları: hepsi sunucudan gelen gerçek sayılar.</summary>
    async Task StatsAsync()
    {
        var data = await Get("overview");
        if (data is null) return;
        var d = data.Value;
        _stats.Children.Clear();
        foreach (var (title, value) in new[]
        {
            ("Sunucu", S(d, "guild")), ("Üye", BackendClient.Num(d, "members").ToString("N0")), ("Çevrimiçi", BackendClient.Num(d, "online").ToString("N0")),
            ("Açık ticket", BackendClient.Num(d, "tickets").ToString()), ("Discord botu", S(d, "bot"))
        })
        {
            var box = new StackPanel { MinWidth = 96 };
            box.Children.Add(Ui.Label(title, 11, "#B58FE8"));
            box.Children.Add(Ui.Label(value, 16, "#F7F2FF"));
            var card = Card(box);
            card.Margin = new Thickness(0, 0, 10, 0);
            _stats.Children.Add(card);
        }
    }

    async Task<JsonElement?> Get(string path, object? body = null, bool post = false)
    {
        var (data, error) = await ServerProcess.Client().ManageAsync(Account.Token, path, body, post);
        if (error.Length == 0) return data;
        _status.Text = "⚠ " + error;
        return null;
    }

    async Task<bool> Act(string sub, params (string, string)[] args)
    {
        var data = await Get("action", new { sub, args = args.ToDictionary(a => a.Item1, a => a.Item2) });
        if (data is null) return false;
        _status.Text = BackendClient.Str(data.Value, "text");
        return true;
    }

    static bool Confirm(string text)
        => MessageBox.Show(text, "Aria · Onay", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    static IEnumerable<JsonElement> Items(JsonElement e, string name) => e.GetProperty(name).EnumerateArray().ToList();
    static string S(JsonElement e, string n) => BackendClient.Str(e, n);
    static bool F(JsonElement e, string n) => BackendClient.Flag(e, n);

    static Border Card(UIElement child) => new()
    {
        Child = child, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 10),
        Background = Ui.Brush("#B0160429"), BorderBrush = Ui.Brush("#809A3DFF"), BorderThickness = new Thickness(1)
    };

    static StackPanel Section(string title)
    {
        var p = new StackPanel();
        p.Children.Add(Ui.Label(title, 14.5, "#F7F2FF"));
        return p;
    }

    static Ellipse Face(string url, double size)
    {
        var e = new Ellipse { Width = size, Height = size, Fill = Ui.Brush("#3B1C80"), Margin = new Thickness(0, 0, 10, 0) };
        if (url.Length > 0)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(url);
            image.DecodePixelWidth = 96;
            image.EndInit();
            e.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        return e;
    }

    static ScrollViewer Scroll(UIElement child) => new() { Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };

    async Task ShowAsync()
    {
        int mine = ++_load;
        _body.Content = Ui.Label("Yükleniyor…");
        try
        {
            UIElement? view = _tab switch
            {
                Tab.Members => await MembersAsync(),
                Tab.Roles => await RolesAsync(),
                Tab.Bot => await BotAsync(),
                Tab.Invite => Invite(),
                _ => await LogAsync()
            };
            if (mine == _load) _body.Content = view;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or UriFormatException)
        {
            if (mine == _load) { _body.Content = null; _status.Text = "⚠ Veri okunamadı: " + ex.Message; }
        }
    }

    // ---- Üyeler ----
    string _selected = "";

    async Task<UIElement?> MembersAsync()
    {
        var data = await Get("members");
        if (data is null) return null;
        var members = Items(data.Value, "members").ToList();

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        var search = new TextBox { Style = Ui.Style("ABox"), ToolTip = "İsim ya da ID ara", Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(search, Dock.Top);
        left.Children.Add(search);
        var list = new ListBox { Style = Ui.Style("AList"), ItemContainerStyle = Ui.Style("ARow") };
        left.Children.Add(list);
        grid.Children.Add(left);

        var detail = new ContentControl();
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);

        void Fill()
        {
            var q = search.Text.Trim();
            list.Items.Clear();
            foreach (var m in members.Where(m => q.Length == 0 || S(m, "display").Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                                  || S(m, "name").Contains(q, StringComparison.OrdinalIgnoreCase) || S(m, "id").Contains(q)))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Face(S(m, "avatar"), 32));
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = S(m, "display") + (F(m, "bot") ? "  (bot)" : ""), FontSize = 13.5 });
                text.Children.Add(new TextBlock { Text = S(m, "role") + (F(m, "owner") ? "  •  ARIA yöneticisi" : F(m, "access") ? "  •  erişim açık" : "  •  erişim yok"), FontSize = 11, Foreground = Ui.Brush("#B58FE8") });
                row.Children.Add(text);
                var item = new ListBoxItem { Content = row, Tag = S(m, "id") };
                list.Items.Add(item);
                if (S(m, "id") == _selected) item.IsSelected = true;
            }
        }
        search.TextChanged += (_, _) => Fill();
        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: string id }) return;
            _selected = id;
            await DetailAsync(detail, id);
        };
        Fill();
        if (list.SelectedItem is null) detail.Content = Ui.Label("Ayrıntı için soldan bir üye seçin.", 13, "#B58FE8");
        return grid;
    }

    async Task DetailAsync(ContentControl host, string id)
    {
        var data = await Get("member?id=" + id);
        var roleData = await Get("roles");
        if (data is null || roleData is null || id != _selected) return;
        var d = data.Value;
        bool owner = F(d, "owner");
        var effective = BackendClient.Strings(d, "effective");
        var own = BackendClient.Strings(d, "own");
        var memberRoles = BackendClient.Strings(d, "roles");
        async Task Reload() { var msg = _status.Text; await DetailAsync(host, id); _status.Text = msg; }
        async Task Do(string sub, params (string, string)[] args) { if (await Act(sub, args)) await Reload(); }

        var page = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Face(S(d, "avatar"), 56));
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(Ui.Label(S(d, "display"), 17, "#F7F2FF"));
        who.Children.Add(Ui.Label($"{S(d, "name")}  •  {id}" + (S(d, "timeout").Length > 0 ? "  •  susturulmuş" : ""), 11.5, "#B58FE8"));
        head.Children.Add(who);
        page.Children.Add(Card(head));

        var access = Section("1 · ARIA uygulaması erişimi");
        access.Children.Add(Ui.Label("Bu kişi bilgisayardaki ARIA programını açabilir mi? Discord sunucusundaki üyeliğini ETKİLEMEZ.", 12, "#B58FE8"));
        access.Children.Add(Ui.Label(owner ? "Ana yönetici: her zaman açık ve korumalı." : F(d, "blocked") ? "Kısıtlı" : F(d, "access") ? "Açık" : "Kapalı"));
        if (!owner)
        {
            var row = new WrapPanel();
            row.Children.Add(Ui.Button("Erişimi aç", async () => { if (await Act("unblock", ("kullanici", id))) await Do("grant", ("izin", Caps.Access), ("kullanici", id)); }, primary: true));
            row.Children.Add(Ui.Button("Erişimi kapat", async () => await Do("block", ("kullanici", id))));
            access.Children.Add(row);
        }
        page.Children.Add(Card(access));

        var caps = Section("2 · ARIA uygulamasında neleri kullanabilir");
        caps.Children.Add(Ui.Label("İşaretlenen özellikler ARIA programının içinde açılır. Discord yetkisi vermez.", 12, "#B58FE8"));
        var capRow = new WrapPanel();
        foreach (var (key, title) in Caps.All)
        {
            bool mine = own.Contains(key), fromRole = !mine && effective.Contains(key);
            var box = new CheckBox { Style = Ui.Style("ACheck"), Content = title + (fromRole && !owner ? " (rolden)" : ""), IsChecked = owner || mine || fromRole, IsEnabled = !owner && !fromRole };
            box.Click += async (_, _) => await Do(box.IsChecked == true ? "grant" : "revoke", ("izin", key), ("kullanici", id));
            capRow.Children.Add(box);
        }
        caps.Children.Add(capRow);
        if (!owner && !F(d, "access")) caps.Children.Add(Ui.Label("İzinler, ARIA erişimi açıldığında geçerli olur.", 12, "#B58FE8"));
        page.Children.Add(Card(caps));

        var roles = Section("3 · Discord sunucu rolleri");
        roles.Children.Add(Ui.Label("Bunlar Discord'daki rollerdir; işaretlemek rolü sunucuda gerçekten verir.", 12, "#B58FE8"));
        var roleRow = new WrapPanel();
        foreach (var r in Items(roleData.Value, "roles"))
        {
            var rid = S(r, "id");
            var has = memberRoles.Contains(rid);
            var box = new CheckBox { Style = Ui.Style("ACheck"), Content = S(r, "name"), IsChecked = has, IsEnabled = !F(r, "managed") && !(owner && has) };
            box.Click += async (_, _) => await Do("role", ("kullanici", id), ("rol", rid), ("islem", box.IsChecked == true ? "add" : "remove"));
            roleRow.Children.Add(box);
        }
        roles.Children.Add(roleRow);
        page.Children.Add(Card(roles));

        var mod = Section("4 · Discord sunucusu cezaları");
        mod.Children.Add(Ui.Label("Uyar: yalnızca kayda geçer.  Sustur: süre boyunca yazamaz/konuşamaz.  At: sunucudan çıkar, davetle geri gelebilir.  Banla: geri gelemez.", 12, "#B58FE8"));
        foreach (var w in BackendClient.Strings(d, "warnings")) mod.Children.Add(Ui.Label("• " + w, 12));
        if (owner) mod.Children.Add(Ui.Label("Ana yöneticilere moderasyon uygulanamaz."));
        else
        {
            var reason = new TextBox { Style = Ui.Style("ABox"), ToolTip = "Neden" };
            var minutes = new TextBox { Style = Ui.Style("ABox"), Text = "10", Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
            mod.Children.Add(Ui.Label("Neden", 12)); mod.Children.Add(reason);
            mod.Children.Add(Ui.Label("Susturma süresi (dakika)", 12)); mod.Children.Add(minutes);
            var row = new WrapPanel();
            var name = S(d, "display");
            row.Children.Add(Ui.Button("Uyar", async () => { if (reason.Text.Trim().Length == 0) _status.Text = "Uyarı için neden yazın."; else await Do("warn", ("kullanici", id), ("neden", reason.Text)); }));
            row.Children.Add(Ui.Button("Sustur", async () => await Do("timeout", ("kullanici", id), ("dakika", minutes.Text), ("neden", reason.Text))));
            row.Children.Add(Ui.Button("Susturmayı kaldır", async () => await Do("untimeout", ("kullanici", id))));
            row.Children.Add(Ui.Button("Sunucudan at", async () => { if (Confirm($"{name} sunucudan atılsın mı?")) await Act("kick", ("kullanici", id), ("neden", reason.Text)); }));
            row.Children.Add(Ui.Button("Banla", async () => { if (Confirm($"{name} Discord sunucusundan banlansın mı?")) await Act("ban", ("kullanici", id), ("neden", reason.Text)); }));
            mod.Children.Add(row);
        }
        page.Children.Add(Card(mod));
        host.Content = Scroll(page);
    }

    // ---- Rol bazında izinler ----
    async Task<UIElement?> RolesAsync()
    {
        var data = await Get("roles");
        if (data is null) return null;
        var page = new StackPanel();
        page.Children.Add(Ui.Label("Buradaki işaretler ARIA PROGRAMINDAKİ izinlerdir; Discord'daki rol yetkilerini değiştirmez.", 12.5));
        page.Children.Add(Ui.Label("Bir role verilen izin, o role sonradan eklenen herkes için de geçerli olur.", 12.5, "#FFD166"));
        foreach (var r in Items(data.Value, "roles"))
        {
            var rid = S(r, "id");
            var has = BackendClient.Strings(r, "caps");
            var section = Section("@" + S(r, "name"));
            var row = new WrapPanel();
            foreach (var (key, title) in Caps.All.Prepend(new KeyValuePair<string, string>(Caps.Access, "ARIA erişimi")))
            {
                var box = new CheckBox { Style = Ui.Style("ACheck"), Content = title, IsChecked = has.Contains(key) };
                box.Click += async (_, _) => { if (!await Act(box.IsChecked == true ? "grant" : "revoke", ("izin", key), ("rol", rid))) box.IsChecked = !box.IsChecked; };
                row.Children.Add(box);
            }
            section.Children.Add(row);
            page.Children.Add(Card(section));
        }
        return Scroll(page);
    }

    // ---- Bot ----
    async Task<UIElement?> BotAsync()
    {
        var data = await Get("status");
        if (data is null) return null;
        var page = new StackPanel();
        var bot = Section("Durum");
        bot.Children.Add(Ui.Label(S(data.Value, "text")));
        var row = new WrapPanel();
        row.Children.Add(Ui.Button("Botu başlat", async () => { await Get("bot", new { on = true }); await Task.Delay(2500); Open(Tab.Bot); }, primary: true));
        row.Children.Add(Ui.Button("Botu durdur", async () => { await Get("bot", new { on = false }); Open(Tab.Bot); }));
        row.Children.Add(Ui.Button("Yenile", () => Open(Tab.Bot)));
        bot.Children.Add(row);
        var auto = new CheckBox { Style = Ui.Style("ACheck"), Content = "Windows açılınca sunucuyu ve botu başlat", IsChecked = ServerProcess.AutoStart };
        auto.Click += (_, _) => ServerProcess.AutoStart = auto.IsChecked == true;
        bot.Children.Add(auto);
        bot.Children.Add(Ui.Label("Bilgisayar açık, uyanık, internete bağlı ve Windows oturumu açık olmalı.", 12, "#B58FE8"));
        page.Children.Add(Card(bot));

        var setup = Section("Kurulum");
        var row2 = new WrapPanel();
        row2.Children.Add(Ui.Button("Token ve Client Secret", () => new SetupWindow().Show()));
        row2.Children.Add(Ui.Button("Botu sunucuya ekle / izinleri yenile", () => Ui.Open(
            $"https://discord.com/oauth2/authorize?client_id={AriaIds.ClientId}&scope=bot+applications.commands&permissions=1099780148247&guild_id={AriaIds.GuildId}")));
        setup.Children.Add(row2);
        page.Children.Add(Card(setup));

        var help = Section("Ticket ve soru sorma");
        help.Children.Add(Ui.Label("Ticket düğmeleri için Discord'da istediğiniz kanala /arya ticketpanel yazın.\nEtiketlenecek ek kişiler: /arya destek.\nÜyeler @ARIA yazıp soru sorabilir (kişi başı saatte 10)."));
        page.Children.Add(Card(help));

        var bans = Section("Banlılar");
        var list = Ui.Label("");
        var target = new TextBox { Style = Ui.Style("ABox"), Width = 220, ToolTip = "Kullanıcı ID", Margin = new Thickness(0, 4, 8, 4) };
        var row3 = new WrapPanel();
        row3.Children.Add(Ui.Button("Listele", async () => { var r = await Get("action", new { sub = "bans", args = new { } }); if (r != null) list.Text = S(r.Value, "text"); }));
        row3.Children.Add(target);
        row3.Children.Add(Ui.Button("Banı kaldır", async () => await Act("unban", ("kimlik", target.Text.Trim()))));
        bans.Children.Add(row3);
        bans.Children.Add(list);
        page.Children.Add(Card(bans));
        return Scroll(page);
    }

    // ---- Davet ----
    UIElement Invite()
    {
        var page = new StackPanel();
        void Row(StackPanel section, TextBox box)
        {
            var row = new WrapPanel();
            box.Width = 320; box.Margin = new Thickness(0, 4, 8, 4);
            row.Children.Add(box);
            row.Children.Add(Ui.Button("Kopyala", () => { if (box.Text.Length > 0) { Clipboard.SetDataObject(box.Text, true); _status.Text = "Kopyalandı."; } }));
            section.Children.Add(row);
        }
        var fixedLink = Section("Kalıcı davet");
        Row(fixedLink, new TextBox { Text = AriaIds.Invite, IsReadOnly = true, Style = Ui.Style("ABox") });
        page.Children.Add(Card(fixedLink));

        var once = Section("Tek kullanımlık davet (7 gün)");
        var made = new TextBox { IsReadOnly = true, Style = Ui.Style("ABox") };
        once.Children.Add(Ui.Button("Yeni davet oluştur", async () => { var r = await Get("invite", post: true); if (r != null) made.Text = S(r.Value, "url"); }, primary: true));
        Row(once, made);
        once.Children.Add(Ui.Label("Davetle katılan kişi yine de ARIA erişimi almaz; erişimi Üyeler bölümünden ayrıca açarsınız.", 12, "#B58FE8"));
        page.Children.Add(Card(once));
        return page;
    }

    async Task<UIElement?> LogAsync()
    {
        var data = await Get("logs");
        if (data is null) return null;
        var lines = BackendClient.Strings(data.Value, "lines");
        var list = new ListBox { Style = Ui.Style("AList") };
        foreach (var l in lines.Length == 0 ? new[] { "Henüz kayıt yok." } : lines) list.Items.Add(l);
        return list;
    }
}
