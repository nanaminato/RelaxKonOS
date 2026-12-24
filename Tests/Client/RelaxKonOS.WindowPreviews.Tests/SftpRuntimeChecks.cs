using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Protocol.ServerCenter;

internal static class SftpRuntimeChecks
{
    internal static async Task RunAsync()
    {
        static string Required(string name) => Environment.GetEnvironmentVariable("RK_SFTP_TEST_" + name)
            is { Length: > 0 } value ? value : throw new InvalidOperationException("Missing SFTP test setting: " + name);
        var pins = Required("PINS").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var password = Required("PASSWORD");
        var directory = Required("DIRECTORY");
        if (!directory.StartsWith("/var/tmp/rk-sftp-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(directory["/var/tmp/rk-sftp-".Length..], "N", out _))
            throw new InvalidOperationException("Expected a private test directory.");
        var path = directory + "/probe-" + Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var target = new ServerHostTarget(Guid.NewGuid().ToString("N"), "SFTP test", Required("HOST"), 22,
            Required("USER"), null, null, now, now);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var resolver = new ServerCenterConnectionResolver(null!, null!, new SshNetServerCenterTransportFactory());
        async Task<SshDesktopSession> Connect(bool accept)
        {
            await using var verified = await resolver.ConnectAsync(target, new ServerCenterSshCredential.Password(password),
                key => accept && pins.Contains(key.Fingerprint, StringComparer.Ordinal)
                    ? ServerHostKeyTrust.Trusted : ServerHostKeyTrust.Changed, ct);
            return SshDesktopSession.ForFileBrowser(verified, password);
        }
        try
        {
            (await Connect(false)).Disconnect();
            throw new InvalidOperationException("Untrusted host reached a file session.");
        }
        catch (ServerCenterHostKeyRejectedException error) when (error.Trust == ServerHostKeyTrust.Changed) { }
        var first = await Connect(true);
        var stale = new SshExplorerClient(first).Bind(first.CaptureFileSource(), ct);
        var bytes = Guid.NewGuid().ToByteArray();
        try
        {
            await stale.CreateEditorFileAsync(path, bytes, ct);
            try
            {
                await stale.CreateEditorFileAsync(path, [0], ct);
                throw new InvalidOperationException("Exclusive create overwrote a file.");
            }
            catch (RelaxKonOS.AppSDK.EditorWriteConflictException) { }
        }
        finally { first.Disconnect(); }
        if (first.Password != null || first.HostKeyFingerprint != null || first.IsConnected)
            throw new InvalidOperationException("Disconnected session retained its credentials.");
        var second = await Connect(true);
        try
        {
            try
            {
                await stale.ReadFileAsync(path, ct);
                throw new InvalidOperationException("A previous file session was reused.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            var active = new SshExplorerClient(second).Bind(second.CaptureFileSource(), ct);
            if ((await active.ReadFileAsync(path, ct))?.SequenceEqual(bytes) != true)
                throw new InvalidOperationException("SFTP data changed.");
            await active.DeleteAsync(path, ct);
            Console.WriteLine("PASS real SFTP trust rejection, exclusive create, session invalidation, reconnect, verified read and delete.");
        }
        finally { second.Disconnect(); }
    }
}
