using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Aria;

// keygen <ozel.pem>  |  sign <Aria-Setup.exe> <surum> <ozel.pem>
string Password()
{
    var env = Environment.GetEnvironmentVariable("ARIA_SIGN_PASSWORD");
    if (!string.IsNullOrEmpty(env)) return env;
    Console.Write("Anahtar parolasi: ");
    var sb = new StringBuilder();
    for (var k = Console.ReadKey(true); k.Key != ConsoleKey.Enter; k = Console.ReadKey(true))
    {
        if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
        else sb.Append(k.KeyChar);
    }
    Console.WriteLine();
    return sb.ToString();
}

if (args.Length == 2 && args[0] == "keygen")
{
    if (File.Exists(args[1])) { Console.Error.WriteLine("Dosya zaten var, uzerine yazilmadi."); return 1; }
    var pw = Password();
    if (pw.Length < 10) { Console.Error.WriteLine("Parola en az 10 karakter olmali."); return 1; }
    using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllText(args[1], ec.ExportEncryptedPkcs8PrivateKeyPem(pw, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000)));
    Console.WriteLine("Ozel anahtar kaydedildi (kimseyle paylasma, depoya koyma).");
    Console.WriteLine("UpdateVerify.cs icindeki PublicKey degeri:");
    Console.WriteLine(Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
    return 0;
}
if (args.Length == 4 && args[0] == "sign")
{
    using var ec = ECDsa.Create();
    ec.ImportFromEncryptedPem(File.ReadAllText(args[3]), Password());
    using var f = File.OpenRead(args[1]);
    File.WriteAllBytes(args[1] + ".sig", ec.SignData(UpdateVerify.Message(args[2].TrimStart('v', 'V'), f), HashAlgorithmName.SHA256));
    Console.WriteLine("Imza yazildi: " + args[1] + ".sig");
    return 0;
}
if (args.Length == 4 && args[0] == "verify")
{
    using var f = File.OpenRead(args[1]);
    var ok = UpdateVerify.Verify(args[3], args[2].TrimStart('v', 'V'), f, File.ReadAllBytes(args[1] + ".sig"));
    Console.WriteLine(ok ? "Imza dogru." : "IMZA DOGRULANAMADI.");
    return ok ? 0 : 1;
}
Console.Error.WriteLine("Kullanim: keygen <ozel.pem>  |  sign <Aria-Setup.exe> <surum> <ozel.pem>");
return 1;
