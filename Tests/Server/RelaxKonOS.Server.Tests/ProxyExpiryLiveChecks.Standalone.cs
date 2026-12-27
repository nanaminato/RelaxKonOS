using System.Diagnostics;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Secrets;

internal static partial class ProxyExpiryLiveChecks
{
    // Only the Helper endpoint is a fixture. The installed command, audit, DP keys, scheduler,
    // Unix socket transport, and isolated sing-box process use the production implementations.
    private static async Task VerifyStandaloneAsync(string executable, string root, ProxyServerMaterial material,
        StoredCredential[] grants, IsolatedTransport runtime, TcpListener origin, int port, string fingerprint,
        Guid expired, Guid retained)
    {
        const string mount = "/var/lib/relaxkonos/proxy";
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(executable)
            || !File.ReadLines("/proc/self/mountinfo").Any(line => line.Split(' ')[4] == mount
                && line.Contains(" - tmpfs rk-expiry-fixture ", StringComparison.Ordinal))
            || !File.ReadLines("/proc/self/mountinfo").Any(line => line.Split(' ')[4] == "/etc/relaxkonos/proxy"
                && line.Contains(" - tmpfs rk-expiry-keys ", StringComparison.Ordinal))
            || Directory.EnumerateFileSystemEntries(mount).Any())
            throw new InvalidOperationException("Requires an empty, private expiry fixture mount.");

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var ct = budget.Token;
        var socket = Path.Combine(root, "h.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socket));
        listener.Listen(4);
        var keys = Directory.CreateDirectory(Path.Combine(root, ".aspnet", "DataProtection-Keys"));
        var provider = DataProtectionProvider.Create(keys, options => options.SetApplicationName(HostDataProtection.ApplicationName));
        var store = new ProxyServerStore(new ProxyPlatformPaths(), provider, FixtureInstance);
        var due = DateTimeOffset.UtcNow.AddSeconds(4);
        await store.WriteAsync(ProxyServerState.Empty with
        {
            Published = material, Credentials = [grants[0] with { ExpiresAt = due }, grants[1]]
        }, ct);
        var ledger = Path.Combine(mount, "state", "proxy-server.protected");
        var original = await File.ReadAllBytesAsync(ledger, ct);
        var originalIndex = await File.ReadAllBytesAsync(ledger + ".expiry", ct);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = root, UseShellExecute = false };
        start.ArgumentList.Add("proxy-expiry-worker");
        start.Environment.Clear();
        start.Environment["HOME"] = root;
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["PrivilegedHelper__SocketPath"] = socket;
        start.Environment["Observability__AuditDatabasePath"] = Path.Combine(root, "audit.db");
        start.Environment["Observability__LogDirectory"] = Path.Combine(root, "logs");
        start.Environment["Observability__InstanceId"] = FixtureInstance.ToString("D");
        start.Environment["Observability__AuditHmacKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        try
        {
            using var live = await ConnectAsync(port, fingerprint, ct);
            using var oldOrigin = await ForwardAsync(origin, live, expired, ct);
            TestAssert.Assert(DateTimeOffset.UtcNow < due, "Grant must be live before the deadline.");
            var receipt = false;
            var verified = false;
            while (!verified)
            {
                using var peer = await listener.AcceptAsync(ct);
                await using var stream = new NetworkStream(peer);
                async Task<T> ReadAsync<T>() where T : class => JsonSerializer.Deserialize<T>(
                    await PrivilegedHelperSocketFraming.ReadAsync(stream, PrivilegedHelperTransportProtocol.MaximumFrameBytes, ct)
                    ?? throw new EndOfStreamException()) ?? throw new InvalidDataException();
                var hello = await ReadAsync<PrivilegedHelperHandshake>();
                TestAssert.Assert(hello.Type == PrivilegedHelperHandshake.HelloType && hello.IsValid(), "Invalid handshake.");
                await PrivilegedHelperSocketFraming.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(PrivilegedHelperHandshake.Welcome()), ct);
                var request = await ReadAsync<PrivilegedOperationRequest>();
                TestAssert.Assert(DateTimeOffset.UtcNow >= due, "No early publication.");
                var result = await runtime.ExecuteAsync(request, ct);
                verified = receipt && request.Operation == PrivilegedOperationKind.ProxyServerStatus && result.Success;
                receipt |= request.Operation == PrivilegedOperationKind.ProxyServerPublicationReceipt && result.Success;
                await PrivilegedHelperSocketFraming.WriteAsync(stream,
                    JsonSerializer.SerializeToUtf8Bytes(PrivilegedOperationFrame.Completed(result)), ct);
            }

            // The response frame can precede the worker's durable commit. Observe only under the same lease.
            await store.Gate.WaitAsync(ct);
            try
            {
                var confirmed = await store.ReadAsync(ct);
                TestAssert.Assert(!process.HasExited && runtime.ApplyCalls == 1 && confirmed.PendingPublication is null
                    && confirmed.Published!.Credentials.Single().Id == grants[1].Id,
                    "An uncertain reply must be recovered from the original receipt.");
            }
            finally { store.Gate.Release(); }
            await AssertClosedAsync(live, ct);
            await AssertClosedAsync(oldOrigin.GetStream(), ct);
            using var denied = await ConnectAsync(port, fingerprint, ct);
            await SendAsync(denied, ((IPEndPoint)origin.LocalEndpoint).Port, expired, ct);
            await AssertClosedAsync(denied, ct);
            TestAssert.Assert(!origin.Pending(), "Expired credential reached origin while Core was offline.");
            using var allowed = await ConnectAsync(port, fingerprint, ct);
            using var allowedOrigin = await ForwardAsync(origin, allowed, retained, ct);
            await store.Gate.WaitAsync(ct);
            try
            {
                var committed = await File.ReadAllBytesAsync(ledger, ct);
                await File.WriteAllBytesAsync(ledger, original, ct);
                await File.WriteAllBytesAsync(ledger + ".expiry", originalIndex, ct);
                try { await store.ReadAsync(ct); throw new InvalidOperationException("Stale ledger accepted."); }
                catch (InvalidDataException e) when (e.Message == "proxy_server.authorization_head_mismatch") { }
                await File.WriteAllBytesAsync(ledger + ".staged", committed, ct);
                TestAssert.Assert((await store.ReadAsync(ct)).Published!.Credentials.Single().Id == grants[1].Id,
                    "Interrupted promotion lost the committed generation.");
            }
            finally { store.Gate.Release(); }
            Console.WriteLine("PASS isolated authorization head: stale state plus index rejected, interrupted promotion recovered.");
            Console.WriteLine("PASS standalone expiry: Core absent, prior connection closed, expired rejected, retained forwarded, original receipt, apply=1.");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync().WaitAsync(Budget);
        }
    }
}
