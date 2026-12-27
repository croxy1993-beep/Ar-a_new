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
        GuildVerified.Text = $"Üyelik doğrulandı: {Account.Verified:HH:mm}";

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
