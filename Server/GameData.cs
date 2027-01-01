namespace Aria.Server;

/// <summary>Oyun soru ve kelime havuzları.</summary>
public static class GameData
{
    // İlk seçenek doğru cevaptır; gösterilirken karıştırılır.
    public static readonly (string q, string[] a)[] Quiz =
    {
        ("Türkiye'nin başkenti neresidir?", new[] { "Ankara", "İstanbul", "İzmir", "Bursa" }),
        ("Güneş Sistemi'nin en büyük gezegeni hangisidir?", new[] { "Jüpiter", "Satürn", "Neptün", "Dünya" }),
        ("İstanbul hangi yıl fethedildi?", new[] { "1453", "1071", "1299", "1923" }),
        ("Dünyanın en yüksek dağı hangisidir?", new[] { "Everest", "K2", "Ağrı", "Kilimanjaro" }),
        ("Cumhuriyet hangi yıl ilan edildi?", new[] { "1923", "1920", "1919", "1938" }),
        ("En büyük okyanus hangisidir?", new[] { "Pasifik", "Atlas", "Hint", "Arktik" }),
        ("Altının kimyasal simgesi nedir?", new[] { "Au", "Ag", "Fe", "Al" }),
        ("Japonya'nın para birimi nedir?", new[] { "Yen", "Yuan", "Won", "Ringgit" }),
        ("İnsan vücudunun en büyük organı hangisidir?", new[] { "Deri", "Karaciğer", "Beyin", "Akciğer" }),
        ("Mona Lisa tablosunu kim yaptı?", new[] { "Leonardo da Vinci", "Michelangelo", "Picasso", "Van Gogh" }),
        ("Türkiye'nin en yüksek dağı hangisidir?", new[] { "Ağrı Dağı", "Erciyes", "Uludağ", "Süphan" }),
        ("\"Kızıl Gezegen\" hangisidir?", new[] { "Mars", "Venüs", "Merkür", "Uranüs" }),
        ("Avustralya'nın başkenti neresidir?", new[] { "Canberra", "Sidney", "Melbourne", "Perth" }),
        ("Ay'a ilk ayak basan insan kimdir?", new[] { "Neil Armstrong", "Buzz Aldrin", "Yuri Gagarin", "Michael Collins" }),
        ("Bitkiler fotosentezde havadan hangi gazı alır?", new[] { "Karbondioksit", "Oksijen", "Azot", "Hidrojen" }),
        ("Türkiye'de kaç il vardır?", new[] { "81", "67", "79", "85" }),
        ("Satrançta en güçlü taş hangisidir?", new[] { "Vezir", "Kale", "Fil", "At" }),
        ("Kanada'nın başkenti neresidir?", new[] { "Ottawa", "Toronto", "Vancouver", "Montreal" }),
        ("Bir byte kaç bittir?", new[] { "8", "4", "16", "32" }),
        ("Eyfel Kulesi hangi şehirdedir?", new[] { "Paris", "Londra", "Roma", "Berlin" }),
        ("En hızlı kara hayvanı hangisidir?", new[] { "Çita", "Aslan", "At", "Ceylan" }),
        ("Van Gölü hangi bölgemizdedir?", new[] { "Doğu Anadolu", "İç Anadolu", "Güneydoğu Anadolu", "Karadeniz" }),
        ("\"Nutuk\" kimin eseridir?", new[] { "Mustafa Kemal Atatürk", "İsmet İnönü", "Namık Kemal", "Ziya Gökalp" }),
        ("Bir altıgenin kaç kenarı vardır?", new[] { "6", "5", "7", "8" }),
    };

    public static readonly (string s, bool doğru)[] TrueFalse =
    {
        ("Ahtapotun üç kalbi vardır.", true), ("Güneş bir gezegendir.", false), ("Yarasa uçabilen bir memelidir.", true),
        ("Dünyanın en büyük kıtası Afrika'dır.", false), ("Saf su deniz seviyesinde 100 °C'de kaynar.", true),
        ("Yetişkin bir insanda yaklaşık 206 kemik vardır.", true), ("Balinalar balıktır.", false),
        ("Ankara, Türkiye'nin en kalabalık şehridir.", false), ("Ses ışıktan hızlıdır.", false), ("Penguenler uçamaz.", true),
        ("Elmas karbondan oluşur.", true), ("Venüs, Güneş'e en yakın gezegendir.", false), ("Türk alfabesinde 29 harf vardır.", true),
        ("Pi sayısı tam olarak 3,14'e eşittir.", false), ("Antarktika bir kıtadır.", true), ("Muz bitkisi aslında bir ağaç değil, iri bir ottur.", true),
    };

    // ipucu, kabul edilen cevaplar
    public static readonly (string clue, string[] a)[] Emoji =
    {
        ("☔🌈", new[] { "gökkuşağı" }), ("🐝🍯", new[] { "bal" }), ("🔥🚒", new[] { "itfaiye" }), ("📚🏫", new[] { "okul" }),
        ("✈️🧳", new[] { "tatil", "seyahat", "yolculuk" }), ("🎂🕯️", new[] { "doğum günü" }), ("🌊🏄", new[] { "sörf" }),
        ("🕷️🕸️", new[] { "örümcek", "örümcek ağı" }), ("🚑🏥", new[] { "hastane", "ambulans" }), ("🎣🐟", new[] { "balık tutma", "balık tutmak", "olta", "balıkçılık" }),
        ("🐄🥛", new[] { "süt" }), ("❄️⛄", new[] { "kardan adam", "kış" }), ("🔑🚪", new[] { "anahtar", "kapı" }), ("🌧️☂️", new[] { "şemsiye", "yağmur" }),
        ("⚽🥅", new[] { "gol", "futbol", "kale" }), ("🌋🔥", new[] { "yanardağ", "volkan" }),
    };

    public static readonly (string clue, string[] a)[] Film =
    {
        ("🚢🧊💔", new[] { "titanic", "titanik" }), ("🦁👑", new[] { "aslan kral", "lion king" }), ("🕷️🧑‍🎓", new[] { "örümcek adam", "spider man", "spiderman" }),
        ("🧙⚡👓", new[] { "harry potter" }), ("🦖🏝️", new[] { "jurassic park" }), ("💊🕶️🐇", new[] { "matrix" }),
        ("🐠🔍", new[] { "kayıp balık nemo", "nemo", "finding nemo" }), ("❄️👸⛄", new[] { "karlar ülkesi", "frozen" }),
        ("🧪👨‍🏫💎 (dizi)", new[] { "breaking bad" }), ("🐉👑⚔️ (dizi)", new[] { "game of thrones", "taht oyunları" }),
        ("🦑🎮💰 (dizi)", new[] { "squid game" }), ("🎭💰🏦 (dizi)", new[] { "la casa de papel", "money heist" }),
        ("🚀🌽🕳️", new[] { "interstellar", "yıldızlararası" }), ("💍🌋🧝", new[] { "yüzüklerin efendisi", "lord of the rings" }),
        ("🤠🧸🚀", new[] { "oyuncak hikayesi", "toy story" }), ("🐀👨‍🍳", new[] { "ratatouille", "ratatuy" }), ("🎈🏠👴", new[] { "yukarı bak", "up" }),
    };

    // Şarkı adı emoji ve sanatçı ipucuyla bulunur (söz kullanılmaz).
    public static readonly (string clue, string[] a)[] Song =
    {
        ("🎭🎹 — Queen", new[] { "bohemian rhapsody" }), ("🧟🌕 — Michael Jackson", new[] { "thriller" }), ("💡😎 — The Weeknd", new[] { "blinding lights" }),
        ("📐🫵 — Ed Sheeran", new[] { "shape of you" }), ("🐢🎶 — Luis Fonsi", new[] { "despacito" }), ("🐎🕺 — PSY", new[] { "gangnam style" }),
        ("😘💋 — Tarkan", new[] { "şımarık" }), ("🐑🐑 — Tarkan", new[] { "kuzu kuzu" }), ("🌹🩷 — Barış Manço", new[] { "gülpembe" }),
        ("⛰️⛰️ — Barış Manço", new[] { "dağlar dağlar" }), ("🏆🎤 2003 — Sertab Erener", new[] { "everyway that i can", "every way that i can" }),
        ("🥾🥾👏 — Queen", new[] { "we will rock you" }), ("👁️🐅 — Survivor", new[] { "eye of the tiger" }), ("🚀⏳ — Europe", new[] { "the final countdown", "final countdown" }),
        ("💭🕊️ — John Lennon", new[] { "imagine" }),
    };

    public static readonly string[] ChainStarts = { "elma", "kalem", "deniz", "masa", "kitap", "orman", "yıldız", "balon" };

    // Sesli anlatım oyunu: kelime, söylenmesi yasak olanlar
    public static readonly (string word, string banned)[] Taboo =
    {
        ("Deniz", "su, mavi, yüzmek"), ("Uçak", "gökyüzü, pilot, havalimanı"), ("Kahve", "fincan, sabah, içmek"), ("Okul", "öğretmen, ders, sınıf"),
        ("Telefon", "aramak, ekran, şarj"), ("Dondurma", "soğuk, yaz, külah"), ("Futbol", "top, gol, saha"), ("Kütüphane", "kitap, sessiz, okumak"),
        ("Doktor", "hasta, hastane, ilaç"), ("Yağmur", "bulut, ıslak, şemsiye"), ("Bisiklet", "pedal, tekerlek, sürmek"), ("Ayna", "bakmak, yansıma, cam"),
        ("Pizza", "İtalya, peynir, dilim"), ("Robot", "makine, yapay, metal"), ("Kamp", "çadır, ateş, orman"), ("Sinema", "film, perde, mısır"),
    };
}
