using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

// The only operation available to the evidence reader after a verified handshake.
internal interface IUninstallProbeTransport
{
    Task<UninstallEvidence> InspectAsync(PreviewTargetBinding binding, CancellationToken cancellationToken);
}

internal sealed class SshEvidenceReader(
    IHostTargetStore targets, ISshHostKeyTrustStore trust, ISshCredentialStore credentials,
    IServerCenterConnectionResolver connections, Func<string?> oneTimePassword) : IUninstallEvidenceReader
{
    internal async Task<PreviewTargetBinding> BindAsync(ServerHostTarget host, long generation, CancellationToken ct)
    {
        if (host.LastVerified is not { Installed: true, Mode: { } mode, InstallationId: { } id, Version: { } version }
            || host.InstallationId != id || !ServerInstallationId.IsValid(id) || !Enum.IsDefined(mode)
            || host.HostId != ServerHostTargetRules.HostId(host.SshHost, host.SshPort, host.SshUserName))
            throw new InvalidDataException();
        var keys = await PinnedAsync(host, ct);
        return new(PreviewEntry.RemoteSsh, host.HostId, generation, host.SshUserName, Revision(keys),
            mode, id, Version: version);
    }

    private async Task<ServerHostKeyRecord[]> PinnedAsync(ServerHostTarget host, CancellationToken ct)
    {
        var endpoint = ServerHostTrustRules.EndpointKey(host.SshHost, host.SshPort);
        return (await trust.LoadAsync(ct)).Where(key => ServerHostTrustRules.EndpointKey(key.Host, key.Port) == endpoint)
            .OrderBy(key => key.Algorithm, StringComparer.Ordinal).ToArray();
    }

    private static string Revision(ServerHostKeyRecord[] pins) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(pins)));

    public async Task<UninstallEvidence> ReadAsync(PreviewTargetBinding binding, CancellationToken ct)
    {
        UninstallEvidence Stop(string code) => new(binding,
            ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("ssh", ObservationSourceStatus.Failed, [new("ssh", code, true)])]),
            null, null, Finding.Unknown, [], []);

        ct.ThrowIfCancellationRequested();
        if (binding.Entry != PreviewEntry.RemoteSsh ||
            await targets.FindAsync(binding.HostRef, ct) is not { } host ||
            await BindAsync(host, binding.ConnectionGeneration, ct) != binding)
            return Stop("uninstall.identity.changed");
        var pins = await PinnedAsync(host, ct);
        if (pins.Length == 0 || Revision(pins) != binding.TrustRevision ||
            pins.DistinctBy(key => key.Algorithm, StringComparer.OrdinalIgnoreCase).Count() != pins.Length)
            return Stop("uninstall.trust");
        var endpoint = ServerCenterSshEndpoint.Create(host.SshHost, host.SshPort, host.SshUserName);
        var password = oneTimePassword();
        var saved = string.IsNullOrEmpty(password) ? await credentials.FindAsync(endpoint, ct) : null;
        var credential = string.IsNullOrEmpty(password) ? saved?.ToCredential() : new ServerCenterSshCredential.Password(password);
        if (credential is null) return Stop("uninstall.credential");

        ServerHostKeyTrust Guard(ServerCenterHostKeyObservation key) =>
            key.Port == endpoint.Port && key.Host == endpoint.Host
                ? ServerHostTrustRules.Evaluate(pins, endpoint.Host, endpoint.Port, key.Algorithm, key.PublicKeyBlob)
                : ServerHostKeyTrust.Changed;

        async Task<bool> CurrentAsync() =>
            !ct.IsCancellationRequested && password == oneTimePassword() &&
            await targets.FindAsync(binding.HostRef, ct) == host &&
            Revision(await PinnedAsync(host, ct)) == binding.TrustRevision &&
            (saved is null || saved == await credentials.FindAsync(endpoint, ct));

        try
        {
            // This overload does not persist LastUsedAtUtc. Only the dedicated connection is disposed.
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connect.CancelAfter(TimeSpan.FromSeconds(5));
            await using var session = await connections.ConnectAsync(host, credential, Guard, connect.Token);
            if (session.ObservedHostKey is not { } observed || Guard(observed) != ServerHostKeyTrust.Trusted)
                return Stop("uninstall.trust");
            if (!await CurrentAsync()) return Stop("uninstall.identity.changed");
            if (session.Transport is not IUninstallProbeTransport probe) return Stop("uninstall.unavailable");
            using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
            read.CancelAfter(TimeSpan.FromSeconds(5));
            var result = await probe.InspectAsync(binding, read.Token).WaitAsync(read.Token);
            if (!await CurrentAsync() || session.ObservedHostKey is not { } final ||
                final.Fingerprint != observed.Fingerprint || Guard(final) != ServerHostKeyTrust.Trusted)
                return Stop("uninstall.identity.changed");
            ct.ThrowIfCancellationRequested();
            return result;
        }
        catch (ServerCenterHostKeyRejectedException) { return Stop("uninstall.trust"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Stop("uninstall.timeout"); }
    }
}
