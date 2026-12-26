# ARIA

Windows için kişisel yapay zekâ asistanı (C#, .NET 8, WPF). Sesli komut, bilgisayar kontrolü ve aynı ağdaki telefondan yönetim.

## Kurulum
Releases sayfasından `Aria-Setup.exe` indirip çalıştırın. Kurulumsuz kullanım için `Aria-Windows-x64.zip`.
Gemini API anahtarı uygulamanın Ayarlar bölümüne girilir ve Windows DPAPI ile şifreli saklanır. Depoya anahtar koymayın.

Dağıtım "self-contained"dır: .NET kurulu olması gerekmez, dosya daha büyüktür. "Framework-dependent" derleme daha küçük olur
ama her bilgisayara .NET 8 Desktop Runtime ister; iki kullanıcılı kurulumda self-contained daha sorunsuzdur.

## Derleme
- GitHub: Actions > Build Aria > Run workflow. Çıktılar çalıştırmanın altındaki `aria-windows-x64` Artifact'ındadır.
- Yerel: .NET 8 SDK (ve isteğe bağlı Inno Setup 6) ile `BUILD.bat`.
- Testler: `dotnet run --project tests`

## Güncelleme imzası (bir kez)
1. Kendi bilgisayarınızda: `dotnet run --project tools/Signer -- keygen C:\guvenli-yer\aria-ozel.pem` (parola en az 10 karakter).
2. GitHub > Settings > Secrets and variables > Actions:
   - Variables: `ARIA_UPDATE_PUBLIC_KEY` = komutun yazdığı açık anahtar
   - Secrets: `ARIA_SIGN_KEY` = pem dosyasının tüm içeriği, `ARIA_SIGN_PASSWORD` = parola
3. Sürüm: `v1.1.0` etiketiyle yeni etiket oluşturun. Ayarlardan biri eksikse sürüm "pre-release" olur ve otomatik güncellemeye açılmaz.

Özel anahtarı ve parolayı kimseye göndermeyin, depoya koymayın. Depoya yazma yetkisi olan herkes iş akışını değiştirip
Secrets'ı kullanabilir; hesapta iki adımlı doğrulamayı açın.

## Telefon bağlantısı
Ayarlar > Telefon'u açın ve QR kodunu okutun. Sertifika kendinden imzalı olduğu için tarayıcı uyarır: sertifika ayrıntısındaki
SHA-256 parmak izini Aria'da yazanla karşılaştırın, aynıysa devam edin. Şimdilik yalnızca aynı ağda çalışır.

## Henüz olmayanlar
Discord girişi ve botu, kullanıcı izin sistemi, Gemini dışındaki yapay zekâ sağlayıcıları, yeni ses seçenekleri, yeni arayüz,
masaüstü orb'u ve ev dışından telefon bağlantısı henüz eklenmedi.

## Lisans
Proje için henüz bir lisans seçilmedi; lisans dosyası olmadan başkalarının kopyalama ve dağıtma izni yoktur.
Kullanılan kütüphaneler kendi lisanslarına tabidir: NAudio, QRCoder, Vosk, LibreHardwareMonitor.
