using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Aria;

/// <summary>Telefon bağlantısı için bilgisayara özel, kendinden imzalı sertifika.</summary>
public static class RemoteCert
{
    public static byte[] CreatePfx(IEnumerable<IPAddress> addresses)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=ARIA (" + Environment.MachineName + ")", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        foreach (var a in addresses) san.AddIpAddress(a);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(820));
        return cert.Export(X509ContentType.Pfx);
    }

    public static X509Certificate2 Load(byte[] pfx) => new(pfx);

    /// <summary>Telefondaki sertifika ayrıntısıyla karşılaştırmak için SHA-256 parmak izi.</summary>
    public static string Fingerprint(X509Certificate2 cert)
        => BitConverter.ToString(SHA256.HashData(cert.RawData)).Replace('-', ':');
}
