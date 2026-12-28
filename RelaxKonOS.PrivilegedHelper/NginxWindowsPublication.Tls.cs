using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class NginxWindowsPublication
{
    // Keep non-delete-sharing ancestor handles and read-only file handles through
    // validation, exchange, reload and live checks. No secret goes into the journal.
    private sealed class TlsFiles(string directory) : PinnedDirectoryReader([directory]), IDisposable
    {
        private readonly List<Opened> held = [];
        internal string Stamp { get; private set; } = "";

        internal static TlsFiles? Pin(Grant grant, CancellationToken ct)
        {
            if (grant.Probes?.Tls is not { } leaves) return null;
            var files = OpenPairSet(grant.TlsDirectory!, leaves, grant.Policy, grant.Offer, ct);
            if (files.Stamp == grant.TlsStamp) return files;
            files.Dispose();
            throw new InvalidOperationException();
        }

        internal static TlsFiles OpenPairSet(string path, NginxStaticSitePolicy.Leaves leaves,
            NginxStaticSitePolicy policy, NginxStaticSitePolicy.Selection offer, CancellationToken ct)
        {
            var root = path.Replace('/', '\\');
            RequirePrivateAcl(root, true);
            var files = new TlsFiles(root);
            try
            {
                // The private config tree must never double as a document root.
                // Reject aliases and hold the real sibling directories until the last probe.
                var prefix = Directory.GetParent(root)?.Parent?.FullName ?? throw new InvalidDataException();
                foreach (var name in new[] { offer.ControlRoot, offer.SiteRoot })
                {
                    var site = Validate(Path.Combine(prefix, name));
                    var handle = Open(site, true);
                    files.held.Add(handle);
                    WindowsModuleHostSecurity.RequireProtected(site);
                    files.Stamp = Hash(JsonSerializer.SerializeToUtf8Bytes(new { Previous = files.Stamp, name, handle.Stamp }));
                }
                files.Verify("fallback", leaves.ControlSha256, [policy.DefaultHost, policy.First, policy.Second], ct);
                files.Verify("site", leaves.SiteSha256, [policy.First, policy.Second], ct);
                if (leaves.AlternateSha256 is { } alternate)
                    files.Verify("alternate", alternate, [policy.First, policy.Second], ct);
                return files;
            }
            catch
            {
                files.Dispose();
                throw;
            }
        }

        private void Verify(string slot, string digest, string[] names, CancellationToken ct)
        {
            var chain = Read(slot + ".pem", 1024 * 1024, ct);
            var key = Read(slot + ".key", 16384, ct);
            try { NginxTlsMaterial.Verify(chain, key, digest, names); }
            finally { CryptographicOperations.ZeroMemory(key); }
        }

        private byte[] Read(string file, int limit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, file);
            var opened = Authorized(path, false);
            held.Add(opened);
            RequirePrivateAcl(path, false);
            var size = RandomAccess.GetLength(opened.Handle);
            if (size <= 0 || size > limit) throw new InvalidDataException();
            var bytes = new byte[(int)size];
            try
            {
                var offset = 0;
                while (offset < bytes.Length)
                {
                    var count = RandomAccess.Read(opened.Handle, bytes.AsSpan(offset), offset);
                    if (count == 0) throw new EndOfStreamException();
                    offset += count;
                }
                Stamp = Hash(JsonSerializer.SerializeToUtf8Bytes(new { Previous = Stamp, file, opened.Stamp, Digest = Hash(bytes) }));
                return bytes;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(bytes);
                throw;
            }
        }

        public void Dispose()
        {
            foreach (var handle in held) handle.Dispose();
            held.Clear();
        }
    }
}
