using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria;

public sealed record UpdateInfo(string Tag, Version Ver, string Url, string? SigUrl, bool Newer);

/// <summary>GitHub Releases'tan en son sürümü kontrol eder, yeni varsa indirip sessizce kurar.</summary>
public static class Updater
{
    const string Repo = "croxy1993-beep/Ar-a";
    const string Installer = "Aria-Setup.exe";
    static readonly HttpClient Http = Make();

    static HttpClient Make()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Aria-Updater");
        return h;
    }

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    public static async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
            var r = doc.RootElement;
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
            string? url = null, sig = null;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (name.Equals(Installer, StringComparison.OrdinalIgnoreCase)) url = a.GetProperty("browser_download_url").GetString();
                else if (name.Equals(Installer + ".sig", StringComparison.OrdinalIgnoreCase)) sig = a.GetProperty("browser_download_url").GetString();
            }
            return url is null ? null : new UpdateInfo(tag, ver, url, sig, ver > Current);
        }
        catch { return null; }
    }

    public static async Task DownloadAndRunAsync(UpdateInfo info)
    {
        if (UpdateVerify.PublicKey.Length == 0)
            throw new InvalidOperationException("İmza anahtarı ayarlanmamış, otomatik kurulum kapalı. Sürümü GitHub'dan elle indir.");
        if (info.SigUrl is null) throw new InvalidOperationException("Bu sürümün imza dosyası yok, kurulmadı.");
        var signature = await Http.GetByteArrayAsync(info.SigUrl);

        var dir = Directory.CreateTempSubdirectory("aria-update-").FullName;
        var path = Path.Combine(dir, Installer);
        using (var s = await Http.GetStreamAsync(info.Url))
        using (var f = File.Create(path))
            await s.CopyToAsync(f);

        // Doğrulama ile çalıştırma arasında dosya değiştirilemesin diye yazmaya kapalı tutulur.
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!UpdateVerify.Verify(UpdateVerify.PublicKey, info.Tag.TrimStart('v', 'V'), held, signature))
        {
            held.Dispose();
            File.Delete(path);
            throw new InvalidOperationException("İmza doğrulanamadı: dosya değiştirilmiş olabilir. Kurulmadı.");
        }
        Process.Start(new ProcessStartInfo(path, "/SILENT /NORESTART") { UseShellExecute = true });
    }
}
