using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Server.WebServer.Native;

// A deployment stamp is captured from a verified write, never inferred from a domain or path.
internal sealed class NginxCertificateEvidence(string executable, string entry)
{
    private readonly NginxDirectorySource _files = new([Path.GetDirectoryName(entry)!]);
    private readonly NginxDirectorySource _binary = new([Path.GetDirectoryName(executable)!]);

    private string Instance() => _binary.Identify(executable) + ":" + _files.Identify(entry);

    private static string Stamp(string instance, string file, string pathStamp, ReadOnlyMemory<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            "nginx.tls.1", instance, file, pathStamp, Convert.ToHexStringLower(SHA256.HashData(bytes.Span))
        })));

    internal async Task<string?> CaptureAsync(string file, string expected, CancellationToken ct)
    {
        var instance = Instance();
        var bytes = Encoding.UTF8.GetBytes(expected);
        var materialized = await _files.ReadAsync(file, bytes.Length, ct);
        return materialized.Bytes.Span.SequenceEqual(bytes) && instance == Instance()
            ? Stamp(instance, file, materialized.PathStamp, materialized.Bytes) : null;
    }

    internal async Task<string?> VerifyAsync(IReadOnlyDictionary<string, string> expected, string chain, string key,
        Func<string, bool> covers, CancellationToken ct)
    {
        if (expected.Count == 0) return null;
        var instance = Instance();
        var graph = await new NginxConfigurationReader(_files, TimeProvider.System).ReadGraphAsync(instance, entry, ct);
        var projection = NginxSiteProjection.From(graph, ct);
        if (projection.Outcome != ObservationOutcome.Complete || instance != Instance()) return null;

        // Reject inherited, dynamically resolved, partially matched or non-HTTP consumers. Neither
        // raw configuration nor key bytes leave the execution identity.
        var verified = new HashSet<NginxNode>(ReferenceEqualityComparer.Instance);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var site in projection.Sites)
        {
            ct.ThrowIfCancellationRequested();
            var origin = site.Block.Origin;
            if (!expected.TryGetValue(origin.Path, out var stamp)) continue;
            var fields = site.Block.Children!;
            var chains = fields.Where(n => n.Directive.Name.Value == "ssl_certificate").ToArray();
            var keys = fields.Where(n => n.Directive.Name.Value == "ssl_certificate_key").ToArray();
            if (chains.Length == 0 && keys.Length == 0) continue; // HTTP redirect in the same file.
            if (!site.ExplicitTls || !matched.Add(origin.Path)
                || chains is not [var leaf] || keys is not [var secret]
                || leaf.Origin != origin || secret.Origin != origin
                || leaf.Directive.Arguments is not [{ IsLiteral: true } cert] || cert.Value != chain
                || secret.Directive.Arguments is not [{ IsLiteral: true } privateKey] || privateKey.Value != key
                || site.Names is not [var names] || names.Directive.Arguments.Count == 0
                || names.Directive.Arguments.Any(a => !a.IsLiteral || !covers(a.Value))
                || Stamp(instance, origin.Path, _files.Identify(origin.Path), origin.Syntax.Source) != stamp)
                return null;
            verified.Add(leaf);
            verified.Add(secret);
        }
        if (matched.Count != expected.Count) return null;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool Unaccounted(IEnumerable<NginxNode> nodes)
        {
            foreach (var node in nodes)
            {
                ct.ThrowIfCancellationRequested();
                if (node.Directive.Name.Value is "ssl_certificate" or "ssl_certificate_key" && !verified.Contains(node))
                {
                    if (node.Directive.Arguments is not [{ IsLiteral: true } path]
                        || !Path.IsPathFullyQualified(path.Value)
                        || string.Equals(Path.GetFullPath(path.Value), Path.GetFullPath(chain), comparison)
                        || string.Equals(Path.GetFullPath(path.Value), Path.GetFullPath(key), comparison))
                        return true;
                }
                if (node.Children != null && Unaccounted(node.Children)) return true;
            }
            return false;
        }
        return !Unaccounted(graph.Nodes) && instance == Instance() ? graph.Revision : null;
    }
}
