using System.Security.Cryptography;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;

namespace RelaxKonOS.Server.Certificate;

// Proxy publication already takes the proxy gate before accessing the
// certificate store. Keep that order for removal, including the queued job.
internal sealed class CertificateInboundGuard(ServerMode? mode, ProxyServerStore? store)
{
    internal sealed class Lease(ProxyPublicationGate? gate, IProxyPlatformPaths? paths, string? generation) : IDisposable
    {
        internal IProxyPlatformPaths? Paths => paths;
        internal string? Generation => generation;
        public void Dispose() => gate?.Release();
    }

    internal static bool References(ProxyServerState state, Guid id)
    {
        static bool Uses(ProxyServerConfiguration configuration, Guid certificate) =>
            configuration?.Inbounds?.Any(entry => entry == null || entry.CertificateId == certificate) != false;
        return Uses(state.Configuration, id) ||
            new[] { state.Published, state.PreviousPublished, state.PendingPublication }
                .Any(material => material != null && Uses(material.Configuration, id));
    }

    internal async Task<Lease?> AcquireAsync(Guid id, bool reviewOnly, CancellationToken ct, bool uninstall = false)
    {
        // Personal hosts cannot manage system inbounds. The listener-free
        // renewal worker has no removal authority or proxy store.
        if (mode == ServerMode.User && !uninstall) return new(null, null, null);
        if (mode is not (ServerMode.System or ServerMode.User) || store == null || id == Guid.Empty) return null;
        var paths = store.PlatformPaths;
        var held = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            if (mode == ServerMode.User)
            {
                ct.ThrowIfCancellationRequested();
                // Only seal the absence of publication. Never adopt an existing generation.
                if (paths is not Proxy.Platform.ProxyPlatformPaths { IsWindowsPersonal: true } ||
                    ProxyServerStore.HasPublicationFiles(paths)) return null;
                return new(null, paths, InboundRecordTransition.EmptyGeneration);
            }
            if (reviewOnly && !ProxyServerStore.HasPublicationFiles(paths)) return new(null, null, null);
            await store.Gate.WaitAsync(timeout.Token);
            held = true;
            var before = reviewOnly ? null : InboundRecordTransition.Generation(paths);
            var state = await store.ReadAsync(timeout.Token);
            if (References(state, id) || !reviewOnly && before != InboundRecordTransition.Generation(paths)) return null;
            held = false;
            return new(store.Gate, paths, before);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or CryptographicException or RuntimePolicyException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally { if (held) store.Gate.Release(); }
    }
}
