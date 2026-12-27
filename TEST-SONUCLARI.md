# Test sonuçları (1.2.0)

## Burada (Linux) yapılanlar
- `dotnet run --project tests`: 143 test geçti. Discord yerine yerel bir taklit sunucu kullanıldı.
- Telefon sayfası mobil boyutlu Chromium'da: QR koduyla eşleşme, canlı görüntü, dokunmatik girdi.
- Uygulamanın tamamı (XAML dahil) Windows WPF derleme dosyalarıyla derlendi: 0 hata.
  NAudio, Vosk, LibreHardwareMonitor, QRCoder ve System.Speech yerine taklit tanımlar kullanıldı.
- İş akışı dosyası actionlint ile denetlendi.

## Yapılmayanlar
- Gerçek paketlerle derleme ve Windows x64 EXE üretimi (NuGet'e erişim yok).
- Windows'ta çalıştırma: giriş penceresi, sunucu paneli, otomatik başlatma, DPAPI, sertifika, QR penceresi.
- Kurulum paketi (Inno Setup) derlemesi.
- Gerçek Discord ile giriş ve bot; gerçek telefon; Tailscale.
