using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Files;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Certificate;

internal sealed partial class FileCertificateStore
{
    // Never grant recursive deletion authority over a material directory. Both retention
    // and explicit deletion must recognize the complete set before the first unlink.
    internal string MaterialDirectory => _root;
    internal static string SelectorRevision(KestrelCertificateSelectorSnapshot selector) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(selector)));

    internal sealed class MaterialRemoval(string storage)
    {
        private readonly PinnedDirectoryReader _reader = new([storage]);
        private readonly List<(string Path, string Stamp, string Digest, int Limit)> _files = [];
        private readonly List<(string Path, string Stamp, string[] Entries)> _directories = [];

        private string[] Inspect(string path, params string[] expected)
        {
            var stamp = _reader.IdentifyDirectory(path);
            var entries = Names(path);
            if (expected.Length != 0 && !entries.SequenceEqual(expected.Order(StringComparer.Ordinal)))
                throw new InvalidDataException();
            _directories.Add((path, stamp, entries));
            return entries;
        }

        private static string[] Names(string path)
        {
            var names = Directory.EnumerateFileSystemEntries(path).Take(129)
                .Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal).ToArray();
            if (names.Length is 0 or > 128) throw new InvalidDataException();
            return names;
        }

        private ReadOnlyMemory<byte> Read(string path, int limit = 1048576)
        {
            var file = _reader.ReadPinned(path, limit);
            if (file.Bytes.IsEmpty) throw new InvalidDataException();
            _files.Add((path, file.PathStamp, Convert.ToHexString(SHA256.HashData(file.Bytes.Span)), limit));
            return file.Bytes;
        }

        private string VerifyMaterial(string path, string prefix, StoredCertificate? current)
        {
            var chain = Read(Path.Combine(path, prefix + "fullchain.pem"));
            if (prefix.Length == 0 && !chain.Span.SequenceEqual(Read(Path.Combine(path, "certificate.pem")).Span))
                throw new InvalidDataException();
            var key = Read(Path.Combine(path, prefix + "private.key"), 16384);
            try { VerifyPair(current, chain.Span, key.Span); }
            finally
            {
                if (MemoryMarshal.TryGetArray(key, out var segment)) CryptographicOperations.ZeroMemory(segment.AsSpan());
            }
            return Convert.ToHexString(SHA256.HashData(chain.Span));
        }

        internal string AddVersion(string path, StoredCertificate? current = null)
        {
            var name = Path.GetFileName(path);
            if (!Guid.TryParseExact(name, "N", out var id) || id == Guid.Empty || name != id.ToString("N"))
                throw new InvalidDataException();
            Inspect(path, "certificate.pem", "fullchain.pem", "private.key");
            return VerifyMaterial(path, "", current);
        }

        internal void AddCertificate(string root, StoredCertificate expected)
        {
            Inspect(root, "current.json", "nginx-fullchain.pem", "nginx-private.key", "versions");
            var versions = Path.Combine(root, "versions");
            var names = Inspect(versions);
            if (!names.Contains(expected.Version)) throw new InvalidDataException();
            foreach (var name in names.Where(name => name != expected.Version))
                AddVersion(Path.Combine(versions, name));

            var current = AddVersion(Path.Combine(versions, expected.Version), expected);
            if (VerifyMaterial(root, "nginx-", expected) != current ||
                !Read(Path.Combine(root, "current.json")).Span.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected, Json)))
                throw new InvalidDataException();
        }

        internal CertificateDeletionReviewDto Review(CertificateMetadataRepository.RemovalState metadata,
            KestrelCertificateSelectorSnapshot selector)
            => new(Revision(metadata, SelectorRevision(selector)), VersionCount, selector.Registered, selector.IsDefault);

        internal int VersionCount => _directories.Count - 2;

        internal string Revision(CertificateMetadataRepository.RemovalState metadata, string selectorRevision)
        {
            // This content revision conveys no authority. Do not send individual paths, key hashes
            // or filesystem identities to a client. The traversal order is ordinal and deterministic.
            var evidence = JsonSerializer.SerializeToUtf8Bytes(new
            {
                metadata, selectorRevision,
                directories = _directories.Select(d => new { d.Stamp, d.Entries }),
                files = _files.Select(f => new { f.Stamp, f.Digest })
            });
            return Convert.ToHexString(SHA256.HashData(evidence));
        }

        internal void Remove()
        {
            foreach (var directory in _directories)
                if (_reader.IdentifyDirectory(directory.Path) != directory.Stamp ||
                    !Names(directory.Path).SequenceEqual(directory.Entries)) throw new InvalidDataException();
            foreach (var file in _files)
                if (_reader.Digest(file.Path, file.Stamp, file.Limit) != file.Digest) throw new InvalidDataException();

            foreach (var file in _files)
                if (!_reader.UnlinkVerified(file.Path, file.Stamp, file.Digest, file.Limit)) throw new InvalidDataException();
            for (var i = _directories.Count - 1; i >= 0; i--)
                if (!_reader.RemoveEmptyChild(_directories[i].Path, _directories[i].Stamp)) throw new InvalidDataException();
        }
    }

    private static bool UnverifiedMaterial(Exception ex) => ex is IOException or InvalidDataException
        or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException;

    public async Task<CertificateDeletionReviewDto?> ReviewDeletionAsync(StoredCertificate expected,
        KestrelCertificateSelectorSnapshot selector, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var plan = new MaterialRemoval(_root);
            plan.AddCertificate(CertificateRoot(expected.Id), expected);
            return plan.Review(await _metadata.ReviewDeletionAsync(expected, ct), selector);
        }
        catch (Exception ex) when (UnverifiedMaterial(ex) || ex is Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAsync(StoredCertificate expected, string revision,
        Func<KestrelCertificateSelectorSnapshot> selector, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var plan = new MaterialRemoval(_root);
            plan.AddCertificate(CertificateRoot(expected.Id), expected);
            await _metadata.DeleteAsync(expected, state =>
            {
                if (plan.Review(state, selector()).Revision != revision)
                    throw new CertificateOperationException("certificate.removal_changed");
            }, plan.Remove, cancellationToken);
        }
        catch (Exception ex) when (UnverifiedMaterial(ex))
        {
            throw new CertificateOperationException("certificate.material_unavailable", ex);
        }
        finally { _gate.Release(); }
    }
}
