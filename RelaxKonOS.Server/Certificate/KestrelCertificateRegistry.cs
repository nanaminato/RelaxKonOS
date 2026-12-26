using System.Net.Security;
using System.Security.Cryptography;

namespace RelaxKonOS.Server.Certificate;

/// <summary>Thread-safe SNI certificate selector for Kestrel. A fully validated new version
/// replaces all of its hostname bindings atomically; old material stays alive for connections
/// that already selected it.</summary>
internal sealed record KestrelCertificateSelectorSnapshot(bool Registered, bool IsDefault, IReadOnlyList<string> HostNames,
    string? FingerprintSha256, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter);

internal sealed class KestrelCertificateRegistry : IDisposable
{
    private readonly Dictionary<Guid, SslStreamCertificateContext> _certificates = [];
    private readonly Dictionary<string, Guid> _hostBindings = new(StringComparer.OrdinalIgnoreCase);
    // Retired keys are still needed by handshakes that selected them before the swap.
    // Avoid extending their lifetime, but release any surviving containers on host shutdown.
    private readonly List<WeakReference<SslStreamCertificateContext>> _retired = [];
    private Guid? _defaultCertificateId;
    private readonly object _gate = new();

    public SslStreamCertificateContext? Select(string? hostName)
    {
        lock (_gate)
        {
            var name = CertificateUsagePolicy.NormalizeName(hostName);
            if (name is not null && _hostBindings.TryGetValue(name, out var certificateId)
                && _certificates.TryGetValue(certificateId, out var selected)) return selected;
            if (name is not null && !name.StartsWith("*.", StringComparison.Ordinal) && name.IndexOf('.') is var dot && dot > 0
                && _hostBindings.TryGetValue("*." + name[(dot + 1)..], out var wildcardId)
                && _certificates.TryGetValue(wildcardId, out var wildcard)) return wildcard;
            return _defaultCertificateId is { } fallback && _certificates.TryGetValue(fallback, out var certificate) ? certificate : null;
        }
    }

    public KestrelCertificateSelectorSnapshot Snapshot(Guid certificateId)
    {
        lock (_gate)
        {
            if (!_certificates.TryGetValue(certificateId, out var context)) return new KestrelCertificateSelectorSnapshot(false, false, [], null, null, null);
            var certificate = context.TargetCertificate;
            return new KestrelCertificateSelectorSnapshot(true, _defaultCertificateId == certificateId,
                _hostBindings.Where(item => item.Value == certificateId).Select(item => item.Key).Order(StringComparer.Ordinal).ToArray(),
                certificate.GetCertHashString(HashAlgorithmName.SHA256), new DateTimeOffset(certificate.NotBefore.ToUniversalTime()),
                new DateTimeOffset(certificate.NotAfter.ToUniversalTime()));
        }
    }

    public bool IsActive(Guid certificateId)
    {
        lock (_gate) return _certificates.ContainsKey(certificateId);
    }

    internal bool TryApplyRecovery(Guid certificateId, RenewalRecoveryBaseline expected, SslStreamCertificateContext replacement,
        Func<bool> commit)
    {
        var leaf = replacement.TargetCertificate;
        if (!leaf.HasPrivateKey || leaf.NotBefore.ToUniversalTime() > DateTime.UtcNow || leaf.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
            return false;
        lock (_gate)
        {
            var current = Snapshot(certificateId);
            if (!current.Registered || current.FingerprintSha256 != expected.Fingerprint || current.IsDefault != expected.IsDefault
                || !current.HostNames.SequenceEqual(expected.HostNames) || !commit()) return false;
            // Binding and default identity already match. Swap only the immutable TLS material.
            Retire(certificateId);
            _certificates[certificateId] = replacement;
            return true;
        }
    }

    public bool Activate(Guid certificateId, SslStreamCertificateContext context, IReadOnlyList<string> hostNames, bool makeDefault = false)
    {
        var certificate = context.TargetCertificate;
        var names = hostNames.Select(CertificateUsagePolicy.NormalizeName).ToArray();
        if (!certificate.HasPrivateKey || certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow
            || certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow || names.Length == 0 || names.Any(name => name is null)) return false;
        lock (_gate)
        {
            foreach (var host in _hostBindings.Where(item => item.Value == certificateId).Select(item => item.Key).ToArray()) _hostBindings.Remove(host);
            foreach (var host in names) _hostBindings[host!] = certificateId;
            // Handshakes already using a context hold their own reference. The registry owns only active versions.
            Retire(certificateId);
            _certificates[certificateId] = context;
            if (makeDefault || _defaultCertificateId is null) _defaultCertificateId = certificateId;
            return true;
        }
    }

    private bool Retire(Guid certificateId)
    {
        if (!_certificates.Remove(certificateId, out var old)) return false;
        _retired.RemoveAll(reference => !reference.TryGetTarget(out _));
        _retired.Add(new(old));
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var context in _certificates.Values) context.TargetCertificate.Dispose();
            foreach (var reference in _retired)
                if (reference.TryGetTarget(out var context)) context.TargetCertificate.Dispose();
            _certificates.Clear();
            _retired.Clear();
            _hostBindings.Clear();
            _defaultCertificateId = null;
        }
    }

    public bool Deactivate(Guid certificateId, string? expectedSha256 = null)
    {
        lock (_gate)
        {
            if (expectedSha256 is not null && (!_certificates.TryGetValue(certificateId, out var current)
                || current.TargetCertificate.GetCertHashString(HashAlgorithmName.SHA256) != expectedSha256)) return false;
            if (!Retire(certificateId)) return false;
            foreach (var host in _hostBindings.Where(item => item.Value == certificateId).Select(item => item.Key).ToArray()) _hostBindings.Remove(host);
            if (_defaultCertificateId == certificateId) _defaultCertificateId = _certificates.Count == 0 ? null : _certificates.Keys.First();
            return true;
        }
    }
}
