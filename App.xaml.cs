using System;
using System.IO;
using System.Windows;

namespace Aria;

public partial class App : Application
{
    public static MainWindow? MainWin;

    static void Log(string text)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTime.Now}] {text}\n\n");
        }
        catch { }
    }

    /// <summary>Geçerli Discord oturumu olmadan ana pencere hiç oluşturulmaz.</summary>
    async void SignInThen(bool show)
    {
        try
        {
            await ServerProcess.EnsureRunningAsync();
            // Kayıtlı oturum hâlâ geçerliyse doğrudan ana ekran; değilse yalnızca giriş ekranı.
            var token = Account.LoadToken();
            var (state, account, _) = token.Length > 0 ? await ServerProcess.Client().CheckAsync(token, true) : (SessionState.Denied, null, "");
            if (state == SessionState.Ok && account != null) Account.Accept(token, account);
            else
            {
                var auth = new AuthWindow();
                var done = new System.Threading.Tasks.TaskCompletionSource();
                auth.Closed += (_, _) => done.TrySetResult();
                auth.Show();
                await done.Task;
                if (!auth.SignedIn) { Shutdown(); return; }
                show = true;
            }
            var w = new MainWindow();
            MainWin = w;
            Account.Watch(w.Relock);
            if (show) { w.Show(); w.Activate(); }
        }
        catch (Exception ex)
        {
            Log(ex.ToString());
            MessageBox.Show(ex.Message, "Aria açılamadı");
            Shutdown();
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ev) =>
        {
            Log(ev.Exception.ToString());
            MessageBox.Show(ev.Exception.Message, "Aria hata verdi");
            ev.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log(ev.ExceptionObject.ToString() ?? "bilinmeyen hata");
        try
        {
            // Arka plan sunucusu: pencere yok, giriş yok.
            if (Array.IndexOf(e.Args, "--server") >= 0)
            {
                ServerProcess.Run(this);
                return;
            }
            if (Array.IndexOf(e.Args, "--panel") >= 0)
            {
                var panel = new SetupWindow();
                panel.Closed += (_, _) => Shutdown();
                panel.Show();
                return;
            }
            // Windows ile başlayınca (--tray) pencere açılmadan sistem tepsisinde çalışır.
            if (Array.IndexOf(e.Args, "--tray") >= 0)
            {
                SignInThen(false);
                return;
            }
            var splash = new SplashWindow();
            splash.Finished += () => SignInThen(true);
            splash.Show();
        }
        catch (Exception ex)
        {
            Log(ex.ToString());
            MessageBox.Show(ex.Message, "Aria açılamadı");
            Shutdown();
        }
    }
}
