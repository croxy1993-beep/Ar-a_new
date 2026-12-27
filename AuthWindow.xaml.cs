using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aria.Server;

namespace Aria;

/// <summary>Ana pencereden önceki ekranlar: giriş, sunucuya katılma ve erişim izni bekleme.</summary>
public partial class AuthWindow : Window
{
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(5) };
    string _token = "";
    bool _checking, _closed;
    public bool SignedIn { get; private set; }

    public AuthWindow()
    {
        InitializeComponent();
        // Resmî Discord logosu kullanılmak istenirse Assets\discord-logo.png olarak eklenir.
        try
        {
            BrandImage.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/discord-logo.png"));
            BrandImage.Visibility = Visibility.Visible;
        }
        catch (System.IO.IOException) { }
        _poll.Tick += async (_, _) => await CheckAsync(false);
        Closed += (_, _) => { _closed = true; _poll.Stop(); };
        Loaded += async (_, _) => await ResumeAsync();
    }

    /// <summary>Kayıtlı oturum varsa doğrudan ilgili aşamaya geçer.</summary>
    async Task ResumeAsync()
    {
        _token = Account.LoadToken();
        if (_token.Length == 0) return;
        LoginStatus.Text = "Oturum doğrulanıyor…";
        await ServerProcess.EnsureRunningAsync();
        await CheckAsync(true);
    }

    void Show(FrameworkElement view, string title)
    {
        foreach (var v in new FrameworkElement[] { LoginView, JoinView, WaitView })
            v.Visibility = v == view ? Visibility.Visible : Visibility.Collapsed;
        CaptionText.Text = Title = title;
    }

    async Task CheckAsync(bool refresh)
    {
        if (_checking || _closed || _token.Length == 0) return;
        _checking = true;
        try
        {
            var (state, account, error) = await ServerProcess.Client().CheckAsync(_token, refresh);
            if (_closed) return;
            if (state == SessionState.Ok && account != null)
            {
                Account.Accept(_token, account);
                SignedIn = true;
                if (JoinView.Visibility == Visibility.Visible)
                {
                    Step3.Text = "✔  Üyelik ve erişim doğrulandı";
                    await Task.Delay(900);
                }
                if (!_closed) Close();
                return;
            }
            if (state == SessionState.ServerDown) { Status(error); return; }
            if (account is null) // oturum artık geçersiz
            {
                SignOut();
                LoginStatus.Text = error;
                return;
            }
            if (account.Stage == "not_member") ShowJoin(account);
            else ShowWait(account);
            _poll.Start();
        }
        finally { _checking = false; }
    }

    void Status(string text)
    {
        if (JoinView.Visibility == Visibility.Visible) Step3.Text = "⚠  " + text;
        else if (WaitView.Visibility == Visibility.Visible) WaitText.Text = text;
        else LoginStatus.Text = text;
    }

    void ShowJoin(AccountInfo a)
    {
        if (JoinView.Visibility != Visibility.Visible)
        {
            Show(JoinView, "ARIA - Sunucuya Katıl");
            Step1.Text = "✔  Discord hesabı doğrulandı: " + a.Name;
            Step2.Text = "○  Davet bağlantısından sunucuya katılmanız bekleniyor";
        }
        JoinTitle.Text = a.Guild.Length > 0 ? a.Guild : "Discord sunucusu";
        Step3.Text = $"○  Henüz üye değilsiniz (son kontrol {DateTime.Now:HH:mm:ss})";
    }

    void ShowWait(AccountInfo a)
    {
        Show(WaitView, "ARIA - Erişim İzni");
        WaitName.Text = a.Display;
        WaitRole.Text = "Sunucu üyesi ✔  •  " + a.Role;
        if (a.Avatar.Length > 0 && WaitAvatar.Tag as string != a.Avatar)
        {
            WaitAvatar.Tag = a.Avatar;
            WaitAvatar.Fill = new ImageBrush(new BitmapImage(new Uri(a.Avatar))) { Stretch = Stretch.UniformToFill };
        }
        WaitTitle.Text = a.Stage == "blocked" ? "ARIA erişiminiz kısıtlandı" : "ARIA erişim izniniz yok";
        WaitText.Text = $"Sunucu üyeliğiniz doğrulandı, ancak ARIA erişimi ayrı bir izindir. Bir yönetici izin verdiğinde bu ekran kendiliğinden ilerler.\nSon kontrol: {DateTime.Now:HH:mm:ss}";
    }

    async void OnLogin(object sender, RoutedEventArgs e)
    {
        LoginButton.IsEnabled = false;
        try
        {
            LoginStatus.Text = "ARIA sunucusu hazırlanıyor…";
            if (!await ServerProcess.EnsureRunningAsync()) { LoginStatus.Text = "ARIA sunucusu başlatılamadı."; return; }
            var client = ServerProcess.Client();
            var (url, poll, error) = await client.StartLoginAsync();
            if (error.Length > 0) { LoginStatus.Text = error; return; }
            Ui.Open(url);
            LoginStatus.Text = "Tarayıcıda Discord girişini tamamlayın…";
            for (int i = 0; i < 200 && !_closed; i++)
            {
                await Task.Delay(1500);
                var (token, pollError) = await client.PollAsync(poll);
                if (pollError.Length > 0) { LoginStatus.Text = pollError; return; }
                if (token.Length == 0) continue;
                _token = token;
                Account.SaveToken(token);
                LoginStatus.Text = "Üyelik ve erişim kontrol ediliyor…";
                Activate();
                await CheckAsync(true);
                return;
            }
            if (!_closed) LoginStatus.Text = "Giriş süresi doldu, yeniden deneyin.";
        }
        catch (Exception ex) { LoginStatus.Text = "Giriş yapılamadı: " + ex.Message; }
        finally { LoginButton.IsEnabled = true; }
    }

    void OnOpenInvite(object sender, RoutedEventArgs e)
    {
        Ui.Open(AriaIds.Invite);
        Step2.Text = "✔  Davet bağlantısı açıldı, katılmanız bekleniyor";
    }

    async void OnRecheck(object sender, RoutedEventArgs e) => await CheckAsync(true);

    void SignOut()
    {
        _poll.Stop();
        var old = _token;
        _token = "";
        Account.ForgetToken();
        if (old.Length > 0) _ = ServerProcess.Client().LogoutAsync(old);
        Show(LoginView, "ARIA - Discord Girişi");
        LoginStatus.Text = "";
    }

    void OnSignOut(object sender, RoutedEventArgs e) => SignOut();
    void OnSetup(object sender, RoutedEventArgs e) => new SetupWindow { Owner = this }.Show();
    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnCancel(object sender, RoutedEventArgs e) => Close();
}
