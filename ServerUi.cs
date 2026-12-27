using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Aria.Server;

namespace Aria;

/// <summary>Arka plandaki sunucu süreci (Aria.exe --server) ve Windows ayarları.</summary>
public static class ServerProcess
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "AriaServer";
    public static string SecretsFile => Path.Combine(ServerHost.DefaultDir, "secrets.bin");
    static byte[] Protect(byte[] b) => ProtectedData.Protect(b, null, DataProtectionScope.CurrentUser);
    static byte[] Unprotect(byte[] b) => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser);
    public static Secrets LoadSecrets() => Secrets.Load(SecretsFile, Unprotect);
    public static void SaveSecrets(Secrets s) => s.Save(SecretsFile, Protect);
    public static BackendClient Client() => new(AriaIds.Port, ServerHost.DefaultDir);

    /// <summary>Penceresiz sunucu modu. Arayüz kapansa da bu süreç çalışmayı sürdürür.</summary>
    public static void Run(Application app)
    {
        try
        {
            Directory.CreateDirectory(ServerHost.DefaultDir);
            var host = new ServerHost(ServerHost.DefaultDir, LoadSecrets);
            host.Start();
            host.Stopped.ContinueWith(_ => app.Dispatcher.Invoke(app.Shutdown));
        }
        catch (SocketException) { app.Shutdown(); } // zaten çalışıyor
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "ARIA sunucusu başlatılamadı");
            app.Shutdown(1);
        }
    }

    public static void Start()
        => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--server") { UseShellExecute = false });

    public static async Task<bool> EnsureRunningAsync()
    {
        var client = Client();
        if (await client.IsUpAsync()) return true;
        Start();
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(500);
            if (await client.IsUpAsync()) return true;
        }
        return false;
    }

    public static bool AutoStart
    {
        get
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunName) != null;
        }
        set
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --server");
            else k.DeleteValue(RunName, false);
        }
    }
}

/// <summary>Bu bilgisayardaki Discord oturumu.</summary>
public static class Account
{
    static string TokenFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria", "session.bin");
    public static AccountInfo? Current { get; private set; }
    static string _token = "";
    static DispatcherTimer? _timer;

    static string Load()
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is IOException or CryptographicException) { return ""; }
    }

    static void Save(string token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TokenFile)!);
        File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
    }

    /// <summary>Boş dönerse giriş geçerlidir. Masaüstü şimdilik yalnızca iki ana yöneticiye açıktır.</summary>
    public static async Task<string> SignInAsync(string? token = null)
    {
        var use = token ?? Load();
        if (use.Length == 0) return "Devam etmek için Discord ile giriş yap.";
        var client = ServerProcess.Client();
        var (state, account, error) = await client.CheckAsync(use);
        if (state != SessionState.Ok) return error;
        if (!account!.Owner)
        {
            await client.LogoutAsync(use);
            return "Masaüstü uygulaması şimdilik yalnızca ana yöneticilere açık.";
        }
        _token = use;
        Current = account;
        Save(use);
        return "";
    }

    /// <summary>Oturum iptal edilirse ya da sunucu uzun süre yoksa <paramref name="locked"/> çağrılır.</summary>
    public static void Watch(Action locked)
    {
        int down = 0;
        bool busy = false;
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            var (state, account, _) = await ServerProcess.Client().CheckAsync(_token);
            busy = false;
            down = state == SessionState.ServerDown ? down + 1 : 0;
            if (state == SessionState.Denied || (state == SessionState.Ok && !account!.Owner) || down >= 3)
            {
                _timer.Stop();
                Current = null;
                locked();
            }
        };
        _timer.Start();
    }

    public static async Task LogoutAsync()
    {
        _timer?.Stop();
        await ServerProcess.Client().LogoutAsync(_token);
        _token = "";
        Current = null;
        try { File.Delete(TokenFile); } catch (IOException) { }
    }
}

static class Ui
{
    public static readonly Brush Back = new SolidColorBrush(Color.FromRgb(11, 6, 20));
    public static readonly Brush Text = new SolidColorBrush(Color.FromRgb(233, 213, 255));

    public static TextBlock Label(string s, double size = 13)
        => new() { Text = s, Foreground = Text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };

    public static Button Button(string s, Action click)
    {
        var b = new Button { Content = s, Margin = new Thickness(0, 4, 6, 4), Padding = new Thickness(12, 7, 12, 7) };
        b.Click += (_, _) => click();
        return b;
    }

    public static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
}

public sealed class LoginWindow : Window
{
    readonly TextBlock _status = Ui.Label("");
    readonly Button _login;
    public bool SignedIn { get; private set; }

    public LoginWindow(string message)
    {
        Title = "ARIA · Discord girişi";
        Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Back;
        _status.Text = message;
        _login = Ui.Button("Discord ile Giriş Yap", async () => await LoginAsync());
        var p = new StackPanel { Margin = new Thickness(28) };
        p.Children.Add(Ui.Label("ARIA", 30));
        p.Children.Add(Ui.Label("ARIA'yı kullanmak için Discord hesabınla giriş yap."));
        p.Children.Add(_login);
        p.Children.Add(Ui.Button("Sunucuya Katıl", () => Ui.Open(AriaIds.Invite)));
        p.Children.Add(Ui.Button("Sunucu paneli (ilk kurulum)", () => new PanelWindow().Show()));
        p.Children.Add(_status);
        Content = p;
    }

    async Task LoginAsync()
    {
        _login.IsEnabled = false;
        try
        {
            if (!await ServerProcess.EnsureRunningAsync()) { _status.Text = "ARIA sunucusu başlatılamadı. Sunucu panelinden günlüğe bak."; return; }
            var client = ServerProcess.Client();
            var (url, poll, error) = await client.StartLoginAsync();
            if (error.Length > 0) { _status.Text = error; return; }
            Ui.Open(url);
            _status.Text = "Tarayıcıda Discord girişini tamamla…";
            for (int i = 0; i < 200 && IsVisible; i++)
            {
                await Task.Delay(1500);
                var (token, pollError) = await client.PollAsync(poll);
                if (pollError.Length > 0) { _status.Text = pollError; return; }
                if (token.Length == 0) continue;
                var fail = await Account.SignInAsync(token);
                if (fail.Length > 0) { _status.Text = fail; return; }
                SignedIn = true;
                Close();
                return;
            }
            _status.Text = "Giriş süresi doldu, yeniden dene.";
        }
        catch (Exception ex) { _status.Text = "Giriş yapılamadı: " + ex.Message; }
        finally { _login.IsEnabled = true; }
    }
}

public sealed class PanelWindow : Window
{
    readonly TextBlock _status = Ui.Label("Durum okunuyor…");
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };

    public PanelWindow()
    {
        Title = "ARIA · Sunucu paneli";
        Width = 520; Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Back;

        var p = new StackPanel { Margin = new Thickness(22) };
        p.Children.Add(Ui.Label("Sunucu ve bot", 20));
        p.Children.Add(_status);
        var server = new WrapPanel();
        server.Children.Add(Ui.Button("Sunucuyu başlat", async () => { await ServerProcess.EnsureRunningAsync(); await RefreshAsync(); }));
        server.Children.Add(Ui.Button("Sunucuyu durdur", async () => { await ServerProcess.Client().AdminAsync("shutdown"); await RefreshAsync(); }));
        server.Children.Add(Ui.Button("Botu başlat", async () => { _status.Text = await ServerProcess.Client().AdminAsync("bot/start"); }));
        server.Children.Add(Ui.Button("Botu durdur", async () => { _status.Text = await ServerProcess.Client().AdminAsync("bot/stop"); }));
        p.Children.Add(server);
        var auto = new CheckBox { Content = "Windows açılınca sunucuyu ve botu başlat", Foreground = Ui.Text, IsChecked = ServerProcess.AutoStart, Margin = new Thickness(0, 8, 0, 8) };
        auto.Click += (_, _) => ServerProcess.AutoStart = auto.IsChecked == true;
        p.Children.Add(auto);
        p.Children.Add(Ui.Label("Sunucunun çalışması için bilgisayar açık, uyanık, internete bağlı ve Windows oturumun açık olmalı."));

        p.Children.Add(Ui.Label("Discord ayarları", 20));
        p.Children.Add(Ui.Label("Bu bilgiler yalnızca bu bilgisayarda, Windows hesabına özel şifreli saklanır. Kimseye gönderme."));
        var token = new PasswordBox { Margin = new Thickness(0, 0, 0, 6) };
        var secret = new PasswordBox();
        p.Children.Add(Ui.Label("Bot Token"));
        p.Children.Add(token);
        p.Children.Add(Ui.Label("Client Secret"));
        p.Children.Add(secret);
        p.Children.Add(Ui.Button("Kaydet ve botu yeniden başlat", async () =>
        {
            var s = ServerProcess.LoadSecrets();
            if (token.Password.Trim().Length > 0) s.BotToken = token.Password.Trim();
            if (secret.Password.Trim().Length > 0) s.ClientSecret = secret.Password.Trim();
            ServerProcess.SaveSecrets(s);
            token.Clear(); secret.Clear();
            await ServerProcess.EnsureRunningAsync();
            await ServerProcess.Client().AdminAsync("bot/stop");
            _status.Text = await ServerProcess.Client().AdminAsync("bot/start");
        }));
        p.Children.Add(Ui.Label("Developer Portal > OAuth2 > Redirects alanına şunu aynen ekle:"));
        p.Children.Add(new TextBox { Text = AriaIds.RedirectUri(AriaIds.Port), IsReadOnly = true });
        var links = new WrapPanel();
        links.Children.Add(Ui.Button("Botu sunucuya ekle", () => Ui.Open(
            $"https://discord.com/oauth2/authorize?client_id={AriaIds.ClientId}&scope=bot+applications.commands&permissions=1099780064262&guild_id={AriaIds.GuildId}")));
        links.Children.Add(Ui.Button("Günlük klasörünü aç", () => { Directory.CreateDirectory(ServerHost.DefaultDir); Ui.Open(ServerHost.DefaultDir); }));
        p.Children.Add(links);
        Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        Loaded += async (_, _) => await RefreshAsync();
    }

    async Task RefreshAsync()
    {
        var text = await ServerProcess.Client().AdminAsync("status", post: false);
        var configured = ServerProcess.LoadSecrets().Complete;
        _status.Text = text + (configured ? "" : "\nBot Token ve Client Secret henüz girilmedi.");
    }
}

/// <summary>Eşleşmiş telefonlar; her biri tek tek kaldırılabilir.</summary>
public sealed class DevicesWindow : Window
{
    public DevicesWindow(RemoteDevices devices)
    {
        Title = "ARIA · Eşleşmiş telefonlar";
        Width = 440; Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Back;
        var p = new StackPanel { Margin = new Thickness(20) };
        void Fill()
        {
            p.Children.Clear();
            var list = devices.List();
            if (list.Count == 0) p.Children.Add(Ui.Label("Eşleşmiş telefon yok."));
            foreach (var d in list)
            {
                p.Children.Add(Ui.Label($"{d.Name} · {d.Id} · {d.Created.ToLocalTime():dd.MM.yyyy HH:mm}"));
                p.Children.Add(Ui.Button("Kaldır", () => { devices.Remove(d.Id); Fill(); }));
            }
        }
        Fill();
        Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
