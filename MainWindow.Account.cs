using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aria.Server;

namespace Aria;

public partial class MainWindow
{
    string _avatarShown = "";

    void AddAccountTrayItems()
    {
        _tray!.ContextMenuStrip!.Items.Add("Sunucu Yönetimi", null, (_, _) => { ShowFromTray(); ShowPage(PageId.Server); ServerView.Open(ServerPage.Tab.Members); });
        _tray.ContextMenuStrip.Items.Add("Eşleşmiş telefonlar", null, (_, _) => { if (Need("phone")) ShowRemoteDevices(); });
        _tray.ContextMenuStrip.Items.Add("Discord oturumunu kapat", null, async (_, _) => { await Account.LogoutAsync(); Relock(); });
    }

    void InitAccount()
    {
        Account.Changed += ApplyAccount;
        ApplyAccount();
    }

    /// <summary>Profil alanı ve yönetici bölümleri yalnızca sunucudan gelen bilgiyle doldurulur.</summary>
    void ApplyAccount()
    {
        var a = Account.Current;
        if (a is null) return;
        var name = a.Display.Length > 0 ? a.Display : a.Name;
        bool online = a.Bot == "çevrimiçi";
        WelcomeText.Text = $"Hoş geldin, {name}!";
        ProfileName.Text = name;
        ProfileRole.Text = "Üye • " + a.Role;
        ProfileDot.Fill = Hex(online ? "#3DFF8B" : "#FFD166");
        ProfileInfo.Text = $"{name} (@{a.Name})\nSunucu: {a.Guild}\nRol: {a.Role}\nÜyelik: {(a.Member ? "doğrulandı" : "yok")}" +
                           $"\nARIA yetkisi: {(a.Owner ? "Yönetici" : "Üye")}\nDiscord botu: {a.Bot}\nSon doğrulama: {Account.Verified:HH:mm:ss}";
        ConnText.Text = "Discord botu: " + a.Bot;
        GuildName.Text = a.Guild;
        GuildRole.Text = $"Sunucu rolün: {a.Role}" + (a.Owner ? "  •  ARIA yöneticisi" : "");
        GuildVerified.Text = "Sunucuya Bağlı ✓";

        HeroQuote.Text = $"\"Her zaman yanındayım, {name}!\"";
        GuildStats.Text = a.Members > 0 ? $"Üye: {a.Members:N0}  •  Çevrimiçi: {a.Online:N0}" : "Üye sayısı alınamadı";
        // Uzaktan izin anahtarlarını yalnızca yöneticiler değiştirebilir.
        RemoteScreenCheck.IsEnabled = a.Owner;
        RemoteControlCheck.IsEnabled = a.Owner;

        var owner = a.Owner ? Visibility.Visible : Visibility.Collapsed;
        NavServer.Visibility = owner;
        OwnerCard.Visibility = owner;
        ProfileServer.Visibility = owner;
        if (!a.Owner && _page == PageId.Server) ShowPage(PageId.Home);

        if (a.Avatar.Length > 0 && a.Avatar != _avatarShown)
        {
            _avatarShown = a.Avatar;
            ProfileAvatar.Fill = new ImageBrush(new BitmapImage(new Uri(a.Avatar))) { Stretch = Stretch.UniformToFill };
        }
    }

    // ---- Asistan sayfasındaki ses halkaları ----
    bool _orbReady;
    void InitOrb()
    {
        if (_orbReady) return;
        _orbReady = true;
        // Konuşurken TTS seviyesi, kayıt sırasında mikrofon seviyesi.
        Orb.Source = () =>
        {
            // Yalnızca gerçek veri: TTS sesinin zarfı. Windows sesi seviye vermez, halkalar durur.
            double voice = 0;
            if (_mouth == 1 && _env != null)
            {
                int i = (int)((DateTime.Now - _envStart).TotalMilliseconds / 40);
                if (i >= 0 && i < _env.Length) voice = _env[i];
            }
            return Math.Max(MicRecorder.Level, voice);
        };
        var label = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        label.Tick += (_, _) => { if (Orb.IsVisible) OrbState.Text = StatusText.Text; };
        label.Start();
    }

    // ---- Telefon sayfasındaki cihaz listesi ----
    internal void RefreshDevices()
    {
        DeviceList.Children.Clear();
        var devices = _remote?.Devices.List() ?? Array.Empty<PairedDevice>();
        if (devices.Count == 0) DeviceList.Children.Add(Ui.Label("Eşleşmiş telefon yok. Soldaki QR kodu okutun.", 12, "#B58FE8"));
        foreach (var d in devices)
        {
            var row = new System.Windows.Controls.DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var remove = Ui.Button("Kaldır", () => _remote!.Devices.Remove(d.Id));
            System.Windows.Controls.DockPanel.SetDock(remove, System.Windows.Controls.Dock.Right);
            row.Children.Add(remove);
            var allowed = new System.Collections.Generic.List<string>();
            if (_sessions.IsApproved(d.Id, RemoteNeed.Screen)) allowed.Add("ekran onaylı");
            if (_sessions.IsApproved(d.Id, RemoteNeed.Control)) allowed.Add("kontrol onaylı");
            row.Children.Add(Ui.Label($"{d.Name} · {d.Created.ToLocalTime():dd.MM.yyyy}" + (allowed.Count > 0 ? "\n" + string.Join(", ", allowed) : ""), 12.5));
            DeviceList.Children.Add(row);
        }
        if (devices.Count > 0) DeviceList.Children.Add(Ui.Button("Açık izinleri şimdi kes", () => { RevokeRemote(); RefreshDevices(); }));
    }

    // ---- İzin denetimi ----
    bool Need(string cap)
    {
        if (Account.Can(cap)) return true;
        ReplyText.Text = $"Bu özellik için iznin yok: {Caps.All.GetValueOrDefault(cap, cap)}. Bir yöneticiden isteyebilirsin.";
        return false;
    }

    bool NeedOwner()
    {
        if (Account.IsOwner) return true;
        ReplyText.Text = "Bu bölüm yalnızca ARIA yöneticilerine açık.";
        return false;
    }

    bool MayOpen(PageId p) => p switch
    {
        PageId.Server or PageId.Settings => NeedOwner(),
        PageId.Assistant => Need("ai_chat"),
        PageId.Phone => Need("phone"),
        PageId.Plugins => Account.Can("app_open") || Need("game_open"),
        _ => true
    };

    // ---- Düğmeler ----
    void OnProfile(object sender, RoutedEventArgs e) => ProfilePopup.IsOpen = !ProfilePopup.IsOpen;

    void OnGoGuild(object sender, RoutedEventArgs e) => Ui.Open("https://discord.com/channels/" + AriaIds.GuildId);

    async void OnAccountLogout(object sender, RoutedEventArgs e)
    {
        ProfilePopup.IsOpen = false;
        await Account.LogoutAsync();
        Relock();
    }

    void OnNavServer(object sender, RoutedEventArgs e)
    {
        ProfilePopup.IsOpen = false;
        ShowPage(PageId.Server);
        if (_page == PageId.Server) ServerView.Open(ServerPage.Tab.Members);
    }

    void OnServerShortcut(object sender, RoutedEventArgs e)
    {
        ShowPage(PageId.Server);
        if (_page == PageId.Server && sender is FrameworkElement { Tag: string tag } && Enum.TryParse<ServerPage.Tab>(tag, out var tab)) ServerView.Open(tab);
    }

    /// <summary>Uygulamayı kapatıp giriş ekranından yeniden açar; telefon bağlantısı da kesilir.</summary>
    internal void Relock()
    {
        RevokeRemote();
        StopRemote();
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
        QuitApp();
    }
}
