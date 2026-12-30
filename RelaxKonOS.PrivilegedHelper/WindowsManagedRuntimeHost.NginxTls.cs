using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class WindowsManagedRuntimeHost
{
    // Keep both the file and its ancestors pinned from review through worker
    // turnover. Windows denies writes and replacement while these handles live.
    internal sealed class ReloadInputs : PinnedDirectoryReader, IDisposable
    {
        private readonly List<Opened> _held = [];
        internal string Stamp { get; private set; } = "";

        private ReloadInputs(IEnumerable<string> roots) : base(roots) { }

        internal static ReloadInputs? Capture(WindowsManagedRuntimePolicy policy, NginxGraph graph)
        {
            if (graph.Revision == null) return null;
            ReloadInputs? inputs = null;
            try
            {
                var conf = Path.Combine(policy.NginxRoot, "conf");
                var allowed = policy.NginxTlsRoots.Prepend(conf).Select(Path.TrimEndingDirectorySeparator).ToArray();
                var roots = new HashSet<string>(StringComparer.Ordinal);
                var paths = new Dictionary<string, int>(StringComparer.Ordinal);
                void Collect(IReadOnlyList<NginxNode> nodes)
                {
                    foreach (var node in nodes)
                    {
                        if (node.Children != null) Collect(node.Children);
                        var name = node.Directive.Name.Value;
                        if (name is not ("ssl_certificate" or "ssl_certificate_key")) continue;
                        if (node.Children != null || node.Directive.Arguments is not [{ IsLiteral: true } word])
                            throw new InvalidDataException();
                        // Nginx resolves relative TLS files under the main config
                        // directory, including directives in nested includes.
                        var value = word.Value.Replace('/', '\\');
                        var path = Validate(Path.IsPathRooted(value) ? value : Path.Combine(conf, value));
                        var root = allowed.FirstOrDefault(r => path.StartsWith(r + '\\', StringComparison.Ordinal))
                            ?? throw new UnauthorizedAccessException();
                        roots.Add(root);
                        var limit = name == "ssl_certificate" ? 1024 * 1024 : 16384;
                        paths[path] = Math.Min(paths.GetValueOrDefault(path, limit), limit);
                        if (paths.Count > 256) throw new InvalidDataException();
                    }
                }
                Collect(graph.Nodes);
                inputs = new ReloadInputs(roots);
                var material = new List<(string Path, string Identity, string Digest)>();
                foreach (var (path, limit) in paths)
                {
                    var file = inputs.Authorized(path, false);
                    inputs._held.Add(file);
                    material.Add((path, file.Stamp, HashFile(file, limit)));
                }
                // Only the combined digest is persisted. No key or file name is
                // returned through the pipe or added to the operation history.
                inputs.Stamp = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    graph.Revision,
                    Files = material.Select(m => new { m.Path, m.Identity, m.Digest })
                })));
                var result = inputs;
                inputs = null;
                return result;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                return null;
            }
            finally { inputs?.Dispose(); }
        }

        private static string HashFile(Opened file, int limit)
        {
            var length = RandomAccess.GetLength(file.Handle);
            if (length <= 0 || length > limit) throw new InvalidDataException();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> block = stackalloc byte[8192];
            try
            {
                for (long offset = 0; offset < length;)
                {
                    var size = RandomAccess.Read(file.Handle, block[..(int)Math.Min(block.Length, length - offset)], offset);
                    if (size == 0) throw new EndOfStreamException();
                    hash.AppendData(block[..size]);
                    offset += size;
                }
                return Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            finally { CryptographicOperations.ZeroMemory(block); }
        }

        public void Dispose()
        {
            foreach (var file in _held) file.Dispose();
            _held.Clear();
        }
    }
}
