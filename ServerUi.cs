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

    /// <summary>Discord'dan gelen sorular: araçsız, hafızasız tek seferlik yapay zekâ isteği.</summary>
    static async Task<string> AnswerAsync(string prompt)
    {
        var key = ConfigStore.LoadKey();
        if (key is null) return "Yapay zekâ anahtarı henüz ayarlanmamış.";
        var gemini = new GeminiClient(key);
        // Model seçilmeden istek gönderilemez: uygulamadaki seçim, yoksa hesabın varsayılanı.
        gemini.Model = GeminiClient.PickDefault(await gemini.ListModelsAsync(), ConfigStore.LoadModel());
        return await gemini.SimpleAsync(prompt);
    }

    /// <summary>Penceresiz sunucu modu. Arayüz kapansa da bu süreç çalışmayı sürdürür.</summary>
    public static void Run(Application app)
    {
        try
        {
            Directory.CreateDirectory(ServerHost.DefaultDir);
            var host = new ServerHost(ServerHost.DefaultDir, LoadSecrets);
            host.Community.Answer = AnswerAsync;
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

/// <summary>Bu bilgisayardaki Discord oturumu ve sunucunun doğruladığı profil.</summary>
public static class Account
{
    static string TokenFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria", "session.bin");
    public static AccountInfo? Current { get; private set; }
    public static string Token { get; private set; } = "";
    public static DateTime Verified { get; private set; }
    /// <summary>Profil, rol ya da izin değişti (arayüz yenilensin).</summary>
    public static event Action? Changed;
    static DispatcherTimer? _timer;

    public static bool IsOwner => Current?.Owner == true;
    public static bool Can(string cap) => Current != null && (Current.Owner || Array.IndexOf(Current.Caps, cap) >= 0);

    public static string LoadToken()
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { return ""; }
    }

    public static void SaveToken(string token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TokenFile)!);
        File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
    }

    public static void ForgetToken()
    {
        try { File.Delete(TokenFile); } catch (IOException) { }
    }

    public static void Accept(string token, AccountInfo account)
    {
        Token = token;
        Current = account;
        Verified = DateTime.Now;
    }

    /// <summary>Erişim kaldırılırsa ya da sunucu uzun süre yoksa <paramref name="locked"/> çağrılır.</summary>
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
            var (state, account, _) = await ServerProcess.Client().CheckAsync(Token);
            busy = false;
            down = state == SessionState.ServerDown ? down + 1 : 0;
            if (state == SessionState.Denied || down >= 3)
            {
                _timer.Stop();
                Current = null;
                locked();
            }
            else if (state == SessionState.Ok && account != null)
            {
                Accept(Token, account);
                Changed?.Invoke();
            }
        };
        _timer.Start();
    }

    public static async Task LogoutAsync()
    {
        _timer?.Stop();
        await ServerProcess.Client().LogoutAsync(Token);
        Token = "";
        Current = null;
        ForgetToken();
    }
}

static class Ui
{
    public static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    public static Style Style(string key) => (Style)Application.Current.FindResource(key);
    public static Brush Brush(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;

    public static TextBlock Label(string s, double size = 13, string color = "#ECDCFF")
        => new() { Text = s, Foreground = Brush(color), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };

    public static Button Button(string s, Action click, bool primary = false)
    {
        var b = new Button { Content = s, Style = Style(primary ? "ABtn" : "AGhost") };
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>İlk kurulum: bot token ve Client Secret. Giriş yapılamadığı durumda da buradan düzeltilir.</summary>
public sealed class SetupWindow : Window
{
    public SetupWindow()
    {
        Title = "ARIA · Sunucu kurulumu";
        Width = 480; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = (Brush)Application.Current.FindResource("ABack");
        var p = new StackPanel { Margin = new Thickness(24) };
        var status = Ui.Label("", 13, "#C9A6F5");
        var token = new PasswordBox { Style = Ui.Style("ASecret") };
        var secret = new PasswordBox { Style = Ui.Style("ASecret") };
        p.Children.Add(Ui.Label("Sunucu kurulumu", 20));
        p.Children.Add(Ui.Label("Bu bilgiler yalnızca bu bilgisayarda, Windows hesabına özel şifreli saklanır. Boş bırakılan alan değişmez."));
        p.Children.Add(Ui.Label("Bot Token"));
        p.Children.Add(token);
        p.Children.Add(Ui.Label("Client Secret"));
        p.Children.Add(secret);
        p.Children.Add(Ui.Label("Developer Portal > OAuth2 > Redirects:"));
        p.Children.Add(new TextBox { Text = AriaIds.RedirectUri(AriaIds.Port), IsReadOnly = true, Style = Ui.Style("ABox") });
        p.Children.Add(Ui.Button("Kaydet ve botu yeniden başlat", async () =>
        {
            var s = ServerProcess.LoadSecrets();
            if (token.Password.Trim().Length > 0) s.BotToken = token.Password.Trim();
            if (secret.Password.Trim().Length > 0) s.ClientSecret = secret.Password.Trim();
            ServerProcess.SaveSecrets(s);
            token.Clear(); secret.Clear();
            await ServerProcess.EnsureRunningAsync();
            await ServerProcess.Client().AdminAsync("bot/stop");
            status.Text = "Kaydedildi. " + await ServerProcess.Client().AdminAsync("bot/start");
            ServerProcess.AutoStart = true;
        }, primary: true));
        p.Children.Add(status);
        Content = p;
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
        Background = (Brush)Application.Current.FindResource("ABack");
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
