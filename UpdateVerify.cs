using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Aria;

/// <summary>
/// Güncelleme imzası (ECDSA P-256). İmza hem sürüm numarasını hem dosyanın SHA-256 özetini kapsar;
/// böylece eski bir imzalı kurulum yeni sürüm diye sunulamaz.
/// </summary>
public static class UpdateVerify
{
    /// <summary>"tools\Signer keygen" komutunun verdiği açık anahtar. Boşken otomatik kurulum kapalıdır.</summary>
    public const string PublicKey = "";

    public static byte[] Message(string version, Stream file)
        => Encoding.UTF8.GetBytes($"aria-update\n{version}\n{Convert.ToHexString(SHA256.HashData(file))}");

    public static bool Verify(string publicKey, string version, Stream file, byte[] signature)
    {
        if (string.IsNullOrWhiteSpace(publicKey)) return false;
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return ec.VerifyData(Message(version, file), signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException) { return false; }
        catch (FormatException) { return false; }
    }
}
