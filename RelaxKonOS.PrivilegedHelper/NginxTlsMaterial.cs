using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace RelaxKonOS.PrivilegedHelper;

internal static class NginxTlsMaterial
{
    internal static void Verify(byte[] pem, byte[] bytes, string fingerprint, string[] hosts)
    {
        static void Require(bool valid)
        {
            if (!valid) throw new UnauthorizedAccessException();
        }

        var chars = new char[bytes.Length];
        try
        {
            var utf8 = new UTF8Encoding(false, true);
            var secret = chars.AsSpan(0, utf8.GetChars(bytes, chars)).Trim();
            var block = PemEncoding.Find(secret);
            Require(block.Location.GetOffsetAndLength(secret.Length) == (0, secret.Length));
            var certificates = utf8.GetString(pem);
            var remaining = certificates.AsSpan().Trim();
            var count = 0;
            while (!remaining.IsEmpty)
            {
                var field = PemEncoding.Find(remaining);
                Require(++count <= 16 && field.Location.Start.Value == 0 &&
                    remaining[field.Label].SequenceEqual("CERTIFICATE"));
                remaining = remaining[field.Location.End..].Trim();
            }
            using var leaf = X509Certificate2.CreateFromPem(certificates, secret);
            Require(leaf.HasPrivateKey && Convert.ToHexStringLower(leaf.GetCertHash(HashAlgorithmName.SHA256)) == fingerprint &&
                leaf.NotBefore.ToUniversalTime() <= DateTime.UtcNow && leaf.NotAfter.ToUniversalTime() > DateTime.UtcNow &&
                !leaf.Extensions.OfType<X509BasicConstraintsExtension>().Any(c => c.CertificateAuthority) &&
                !leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(usage =>
                    !usage.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1")) &&
                hosts.All(name => leaf.MatchesHostname(name, allowWildcards: true, allowCommonName: false)));
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException)
        {
            throw new UnauthorizedAccessException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan()));
        }
    }
}
