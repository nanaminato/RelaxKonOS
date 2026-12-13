using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

internal static class SshUninstallEvidenceChecks
{
    private sealed class Factory : IServerCenterSshTransportFactory
    {
        public required ServerCenterHostKeyObservation Key;
        public Action? DuringRead;
        public int Connections, Reads, Closed;
        public IServerCenterSshTransport Create() => new Transport(this);
    }
    private sealed class Transport(Factory owner) : IServerCenterSshTransport, IUninstallProbeTransport
    {
        public bool IsConnected { get; private set; }
        public ServerCenterHostKeyObservation? ObservedHostKey => owner.Key;
        public Task ConnectAsync(ServerCenterSshEndpoint endpoint, ServerCenterSshCredential credential,
            Func<ServerCenterHostKeyObservation, ServerHostKeyTrust> guard, CancellationToken ct)
        {
            owner.Connections++;
            var trust = guard(owner.Key);
            if (trust != ServerHostKeyTrust.Trusted) throw new ServerCenterHostKeyRejectedException(owner.Key, trust);
            IsConnected = true;
            return Task.CompletedTask;
        }
        public Task<UninstallEvidence> InspectAsync(PreviewTargetBinding target, CancellationToken ct)
        {
            owner.Reads++;
            owner.DuringRead?.Invoke();
            return Task.FromResult(new UninstallEvidence(target, ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("probe", ObservationSourceStatus.Succeeded, [])]), target.Mode, target.InstallationId,
                Finding.Present, [], []));
        }
        public Task<ServerCenterSshCommandResult> RunAsync(string command, CancellationToken ct) => throw new Exception("Raw command");
        public Task<ServerCenterSshCommandResult> RunWithInputAsync(string command, string? input, CancellationToken ct) => throw new Exception("Raw input");
        public Task UploadAsync(Stream content, string path, IProgress<double>? progress, CancellationToken ct) => throw new Exception("Upload");
        public Task DownloadAsync(string path, Stream destination, CancellationToken ct) => throw new Exception("Download");
        public IServerCenterSshTunnel OpenLoopbackTunnel(int port, string? path = null) => throw new Exception("Tunnel");
        public ValueTask DisposeAsync() { owner.Closed++; IsConnected = false; return ValueTask.CompletedTask; }
    }

    public static async Task RunAsync()
    {
        var fixture = Directory.CreateTempSubdirectory("ssh-uninstall-");
        try
        {
            var targets = new HostTargetStore(fixture.FullName);
            var keys = new SshHostKeyTrustStore(fixture.FullName);
            var host = ServerHostTargetRules.ApplyVerifiedState(
                ServerHostTargetRules.Create("example.invalid", 22, "preview", null, DateTimeOffset.UnixEpoch),
                new(true, ServerInstallMode.LinuxUser, ServerInstallationId.NewId(), "1.0", null, false,
                    DateTimeOffset.UnixEpoch), DateTimeOffset.UnixEpoch);
            await targets.UpsertAsync(host);
            var endpoint = ServerCenterSshEndpoint.Create(host.SshHost, host.SshPort, host.SshUserName);
            var key = new ServerCenterHostKeyObservation(endpoint.Host, endpoint.Port, "ssh-ed25519", new byte[32]);
            var factory = new Factory { Key = key };
            var resolver = new ServerCenterConnectionResolver(keys, targets, factory);
            var input = "fixture";
            var reader = new SshEvidenceReader(targets, keys, new SshCredentialStore(fixture.FullName), resolver, () => input);
            var untrusted = await reader.BindAsync(host, 1, default);
            Check((await reader.ReadAsync(untrusted, default)).Installed == Finding.Unknown && factory.Connections == 0);
            await keys.TrustAsync(endpoint, key);
            var bound = await reader.BindAsync(host, 2, default);
            string[] Snapshot() => Directory.EnumerateFiles(fixture.FullName).Order(StringComparer.Ordinal)
                .Select(p => p + File.GetLastWriteTimeUtc(p).Ticks + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)))).ToArray();
            var before = Snapshot();
            Check((await reader.ReadAsync(untrusted, default)).Installed == Finding.Unknown && factory.Connections == 0);
            factory.Key = key with { PublicKeyBlob = [1, 2, 3] };
            Check((await reader.ReadAsync(bound, default)).Installed == Finding.Unknown && factory.Reads == 0);
            factory.Key = key;
            Check((await reader.ReadAsync(bound, default)).Installed == Finding.Present && factory.Reads == 1);
            factory.DuringRead = () => input = "changed";
            Check((await reader.ReadAsync(bound, default)).Installed == Finding.Unknown && factory.Reads == 2);
            Check(factory.Connections == 3 && factory.Closed == 3 && before.SequenceEqual(Snapshot()));
            Check((await targets.FindAsync(host.HostId)) == host);
            Console.WriteLine("PASS: SSH preview requires existing trust, rejects changed key and credential, preserves target and trust files.");
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"SSH preview assertion failed at {line}.");
    }
}
