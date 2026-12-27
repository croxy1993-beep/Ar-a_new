using System;
using System.Diagnostics;

namespace Aria;

public partial class MainWindow
{
    void AddAccountTrayItems()
    {
        _tray!.ContextMenuStrip!.Items.Add("Sunucu paneli", null, (_, _) => new PanelWindow().Show());
        _tray.ContextMenuStrip.Items.Add("Eşleşmiş telefonlar", null, (_, _) => ShowRemoteDevices());
        _tray.ContextMenuStrip.Items.Add("Discord oturumunu kapat", null, async (_, _) => { await Account.LogoutAsync(); Relock(); });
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
