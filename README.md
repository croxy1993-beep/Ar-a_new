# ARIA

Windows için kişisel yapay zekâ asistanı (C#, .NET 8, WPF). Sesli komut, bilgisayar kontrolü, telefondan yönetim ve Discord botu.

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
3. Sürüm: `v1.2.0` etiketiyle yeni etiket oluşturun. Ayarlardan biri eksikse sürüm "pre-release" olur ve otomatik güncellemeye açılmaz.

Özel anahtarı ve parolayı kimseye göndermeyin, depoya koymayın. Depoya yazma yetkisi olan herkes iş akışını değiştirip
Secrets'ı kullanabilir; hesapta iki adımlı doğrulamayı açın.

## İlk kurulum (ev bilgisayarı)

**Dikkat:** 1.2.0'dan itibaren Discord girişi zorunludur. Aşağıdaki ayarlar yapılmadan ARIA'nın ana ekranı açılmaz.
Sorun olursa dönebilmek için şu an çalışan sürümün kurulum dosyasını saklayın.

1. https://discord.com/developers/applications adresinde uygulamayı açın (ID 1586411224713928756).
   - **Bot:** "Reset Token" ile token alın. **Server Members Intent** ayarını açın.
   - **OAuth2:** Client Secret'ı alın. Redirects alanına `http://127.0.0.1:47831/auth/callback` ekleyip kaydedin.
2. `Aria-Setup.exe` ile kurun. Açılan giriş ekranında **Sunucu kurulumu**'na basın (daha önce kurduysanız bu adım ve 3. adım gerekmez).
3. Token ve Secret'ı kurulum penceresine girip kaydedin. Bunları sohbete, e-postaya ya da GitHub'a yazmayın.
4. Girişten sonra **Sunucu Yönetimi > Bot Kontrolü > Botu sunucuya ekle** düğmesine basın. Discord'da botun rolünü, yöneteceği rollerin üstüne taşıyın.
5. **Windows açılınca sunucuyu ve botu başlat** kutusunu işaretleyin.
6. ARIA'yı açıp **Discord ile Giriş Yap**'a basın.
7. Windows güç ayarlarında uykuyu kapatın. Bilgisayar açık, uyanık, internete bağlı ve Windows oturumu açık olmalıdır.

## Sunucu nasıl çalışır
`Aria.exe --server` penceresiz çalışır: Discord botu, giriş, oturumlar ve izinler. Yalnızca 127.0.0.1'i dinler.
ARIA penceresi ve uygulaması kapansa da çalışmayı sürdürür. Veriler `%APPDATA%\Aria\server` klasöründedir
(`aria-db.json`, günlük `server.log`). Yedek için bu klasörü kopyalayın.

## Ekranlar
Giriş → (üye değilse) Sunucuya Katıl → (izin yoksa) Erişim İzni → ana ekran. Sunucu üyeliği ve ARIA erişimi ayrı şeylerdir.
Sunucu Yönetimi yalnızca iki ana yöneticiye görünür ve her istek sunucuda ayrıca denetlenir.
Giriş ekranında resmî Discord logosu isterseniz `Assets/discord-logo.png` olarak ekleyin.

## Bot komutları
`/arya status, user, permissions, grant, revoke, block, unblock, role, warn, warnings, timeout, untimeout, kick, ban, unban, bans, logs`.
Hepsi yalnızca iki ana yöneticiye açıktır. `block` ARIA erişimini kapatır; `ban` Discord'dan banlar.
Bir yönetici diğerine bu botla işlem yapamaz; Discord'un kendi menüsünden yapılanı ise bot engelleyemez.

## Ticket, soru sorma ve sesle yönetim
- Discord'da bir kanala `/arya ticketpanel` yazın; üyeler Soru / Hata / İstek düğmeleriyle ticket açar.
  İki yönetici ve `/arya destek` ile eklenenler etiketlenir.
- Üyeler `@ARIA` yazıp soru sorabilir (kişi başı saatte 10). Yapay zekâ bu sırada bilgisayara erişemez.
- ARIA uygulamasında "Ahmet'i 10 dakika sustur" diyebilirsiniz; uygulamadan önce ekranda onay ister.
- Bu özellikler için botu **Sunucu Yönetimi > Bot Kontrolü > Botu sunucuya ekle** ile yeniden yetkilendirin.

## .help ve profil (1.6.0)
Developer Portal > **Bot > Message Content Intent** açık olmalı (noktalı komutlar için).
`.help`, `.profil`, `.profilduzenle`, `.biyografi`, `.baslik`, `.renk`, `.banner`, `.istatistik`, `.rank`, `.rozetler`.
Avatar Discord hesabınızdan alınır. Mesaj içerikleri kaydedilmez; yalnızca sayılır.

## Oyunlar (1.7.0)
`.oyunlar` listeyi gösterir. Her kanalda aynı anda bir oyun oynanır; `.bitir` ile bitirilir.
Puanlar XP'ye eklenir (kişi başı günde en çok 300). `.skor` oyun sıralaması.

## Bot logosu
`aria-discord-logo.png` dosyasını Developer Portal > Bot sayfasında profil resmi olarak yükleyin.

## Telefon ve ev dışından bağlantı
1. Bilgisayara ve telefona Tailscale (https://tailscale.com) kurup aynı hesapla girin. Port yönlendirmesi yapmayın.
2. ARIA'da Ayarlar > Telefon'u açın, QR'ı okutun. QR tek kullanımlıktır ve 10 dakika geçerlidir.
3. Sertifika uyarısında SHA-256 parmak izini ARIA'da yazanla karşılaştırın.

Ekran ve kontrol ayrı ayrı onaylanır. Telefonlar "Eşleşmiş telefonlar" penceresinden tek tek kaldırılır.
Telefon bağlantısını sunucu süreci değil ARIA uygulaması yürütür: uygulama tepside açık olmalıdır.
Ayarlardaki "Windows ile başlat" seçeneğini de açın.

## Bilinen sınırlar
- İkinci yönetici botu kullanabilir ve bu bilgisayarda giriş yapabilir; kendi bilgisayarındaki ARIA henüz bu sunucuya bağlanamaz.
- Erişim izni verilen üyeler yalnızca bu bilgisayarda giriş yapabilir ve bu bilgisayardaki ARIA verilerini kullanır.
- Sunucu süreci çökerse kendiliğinden yeniden açılmaz (bot bağlantısı koparsa yeniden kurulur).
- Discord'da uygulamanın yetkisini geri almak açık oturumu kapatmaz; `/arya block` ya da "oturumu kapat" kullanın.
- Gemini dışındaki yapay zekâ sağlayıcıları, yeni sesler, dört ses animasyonu ve masaüstü orb'u henüz yok.

## Lisans
Proje için henüz bir lisans seçilmedi; lisans dosyası olmadan başkalarının kopyalama ve dağıtma izni yoktur.
Kullanılan kütüphaneler kendi lisanslarına tabidir: NAudio, QRCoder, Vosk, LibreHardwareMonitor.
