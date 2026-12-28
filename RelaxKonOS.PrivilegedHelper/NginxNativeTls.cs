using System.Security.Cryptography;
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
        try
        {
            var pem = new byte[(int)certInfo.Size];
            using (var source = File.OpenRead(Pinned(publicFile))) source.ReadExactly(pem);
            using (var source = File.OpenRead(Pinned(privateFile))) source.ReadExactly(bytes);
            NginxTlsMaterial.Verify(pem, bytes, pair.LeafSha256, hosts);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        Recheck(chain, publicFile, false, certInfo.Stamp, ct);
        Recheck(key, privateFile, false, keyInfo.Stamp, ct);
    }
}
