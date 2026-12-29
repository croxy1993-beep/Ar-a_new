using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria;

/// <summary>"Aria, Ahmet'i sustur" gibi istekler. Yetkiyi sunucu denetler; her değişiklik ekranda onay ister.</summary>
public static class DiscordAdmin
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static string Low(string s) => s.Trim().TrimStart('@').ToLower(Tr);
    static string S(JsonElement e, string n) => BackendClient.Str(e, n);

    public static async Task<string> RunAsync(BackendClient server, string token, Func<string, Task<bool>> confirm,
        string action, string user, string minutes, string reason)
    {
        if (action == "status")
        {
            var (s, err) = await server.ManageAsync(token, "status");
            return err.Length > 0 ? err : S(s, "text");
        }
        if (action is not ("info" or "warn" or "timeout" or "untimeout" or "kick" or "ban" or "open_access" or "close_access"))
            return "Bilinmeyen Discord işlemi.";
        if (Low(user).Length == 0) return "Hangi üye olduğunu sor.";

        var (list, error) = await server.ManageAsync(token, "members");
        if (error.Length > 0) return error;
        var members = list.GetProperty("members").EnumerateArray().Where(m => !BackendClient.Flag(m, "bot")).ToList();
        var q = Low(user);
        var hits = members.Where(m => Low(S(m, "display")) == q || Low(S(m, "name")) == q || S(m, "id") == q).ToList();
        if (hits.Count == 0 && q.Length >= 3) hits = members.Where(m => Low(S(m, "display")).Contains(q) || Low(S(m, "name")).Contains(q)).ToList();
        if (hits.Count == 0) return $"\"{user}\" adında bir üye bulamadım.";
        if (hits.Count > 1) return "Birden fazla kişi uyuyor, hangisi olduğunu sor: " + string.Join(", ", hits.Select(m => $"{S(m, "display")} ({S(m, "name")})"));

        var target = hits[0];
        var id = S(target, "id");
        var who = $"{S(target, "display")} ({S(target, "name")})";
        if (action == "info") return $"{who}: rol {S(target, "role")}, ARIA erişimi {(BackendClient.Flag(target, "access") ? "açık" : "kapalı")}.";
        if (BackendClient.Flag(target, "owner")) return "Ana yöneticiler korumalı; bu işlem onlara uygulanamaz.";

        int.TryParse(minutes, out var min);
        if (action == "timeout" && min <= 0) return "Kaç dakika susturulacağını sor.";
        if (action == "warn" && reason.Trim().Length == 0) return "Uyarının nedenini sor.";

        var question = action switch
        {
            "warn" => $"{who} uyarılsın mı?\nNeden: {reason}",
            "timeout" => $"{who} {min} dakika susturulsun mu?",
            "untimeout" => $"{who} için susturma kaldırılsın mı?",
            "kick" => $"{who} Discord sunucusundan ATILSIN mı?",
            "ban" => $"{who} Discord sunucusundan BANLANSIN mı?",
            "open_access" => $"{who} için ARIA uygulaması erişimi AÇILSIN mı?",
            _ => $"{who} için ARIA uygulaması erişimi KAPATILSIN mı? (Discord üyeliği etkilenmez)"
        };
        if (!await confirm(question)) return "Kullanıcı onaylamadı, işlem yapılmadı.";

        async Task<string> Act(string sub, params (string, string)[] extra)
        {
            var args = new Dictionary<string, string> { ["kullanici"] = id };
            foreach (var (k, v) in extra) args[k] = v;
            var (body, err) = await server.ManageAsync(token, "action", new { sub, args });
            return err.Length > 0 ? "Yapılamadı: " + err : S(body, "text");
        }
        return action switch
        {
            "open_access" => (await Act("unblock")) is var u && u.StartsWith("Yapılamadı") ? u : await Act("grant", ("izin", "access")),
            "close_access" => await Act("block", ("neden", reason)),
            "timeout" => await Act("timeout", ("dakika", min.ToString()), ("neden", reason)),
            _ => await Act(action, ("neden", reason))
        };
    }
}
