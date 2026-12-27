using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class NginxNativePublication
{
    private const string TlsDirectory = Root + "/tls/";
    private sealed record TlsPair(string Chain, string Key, string LeafSha256);
    private sealed record TlsPolicy(TlsPair Site, TlsPair Control, TlsPair? Alternate);

    private static bool UsesPair(NginxHttpSite site, TlsPair pair)
    {
        bool Matches(string directive, string file)
        {
            var nodes = site.Block.Children!.Where(n => n.Directive.Name.Value == directive).ToArray();
            return nodes is [var node] && node.Origin == site.Block.Origin &&
                node.Directive.Arguments is [{ IsLiteral: true } word] && word.Value == TlsDirectory + file;
        }
        return Matches("ssl_certificate", pair.Chain) && Matches("ssl_certificate_key", pair.Key);
    }

    private static void BindTls(TlsPair pair, string[] hosts, Dictionary<string, string> inputs, CancellationToken ct)
    {
        Require(IsDigest(pair.LeafSha256));
        static string Material(string file)
        {
            Require(file is { Length: > 0 and <= 128 } && char.IsAsciiLetterOrDigit(file[0])
                && file.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));
            return TlsDirectory + file;
        }
        var chain = Material(pair.Chain);
        var key = Material(pair.Key);
        using var publicFile = Open(chain, false, ct);
        using var privateFile = Open(key, false, ct);
        var certInfo = Inspect(publicFile, false);
        var keyInfo = Inspect(privateFile, false);
        Require(certInfo.Size is > 0 and <= 1048576 && keyInfo.Size is > 0 and <= 16384
            && (keyInfo.Mode & 0xfff) is 0x100 or 0x180);
        Require(chain != key);
        // Both sites may intentionally use a single SAN certificate.
        Require(inputs.TryAdd(chain, certInfo.Stamp) || inputs[chain] == certInfo.Stamp);
        Require(inputs.TryAdd(key, keyInfo.Stamp) || inputs[key] == keyInfo.Stamp);

        var bytes = new byte[(int)keyInfo.Size];
        var chars = new char[bytes.Length];
        try
        {
            var pem = new byte[(int)certInfo.Size];
            using (var source = File.OpenRead(Pinned(publicFile))) source.ReadExactly(pem);
            using (var source = File.OpenRead(Pinned(privateFile))) source.ReadExactly(bytes);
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
            Require(leaf.HasPrivateKey && Hash(leaf.RawData) == pair.LeafSha256 &&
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
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan()));
        }
        Recheck(chain, publicFile, false, certInfo.Stamp, ct);
        Recheck(key, privateFile, false, keyInfo.Stamp, ct);
    }
}
