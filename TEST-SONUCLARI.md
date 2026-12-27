# Test sonuçları (1.3.0)

## Burada (Linux) yapılanlar
- `dotnet run --project tests`: yerel taklit Discord ile sunucu, izin ve telefon testleri.
- Uygulamanın tamamı (XAML dahil) Windows WPF derleme dosyalarıyla derlendi: 0 hata.
  Dış kütüphaneler yerine taklit tanımlar kullanıldı.

## Yapılmayanlar
- Gerçek Windows derlemesi ve EXE (GitHub Actions'ta yapılacak).
- Yeni ekranlar hiç görüntülenmedi: yerleşim, boyutlar ve açılış sırasındaki XAML hataları Windows'ta denenmeli.
- Gerçek Discord ile üye listesi, rol, davet ve moderasyon; gerçek telefon.
