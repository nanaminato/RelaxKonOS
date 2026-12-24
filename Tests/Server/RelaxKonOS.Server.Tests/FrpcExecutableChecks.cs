using System.Diagnostics;
using System.Security.Cryptography;
using RelaxKonOS.Server.Tunnels;

internal static class FrpcExecutableChecks
{
    internal static async Task RunAsync()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var extension = OperatingSystem.IsWindows() ? ".exe" : "";
        var original = Path.Combine(root, "RelaxKonOS.Server.Tests" + extension);
        var binary = Path.Combine(root, "frpc-fixture-" + Guid.NewGuid().ToString("N") + extension);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            File.Copy(original, binary);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            await CheckAsync(root, original, binary, directory);
        }
        finally
        {
            directory.Delete(true);
            await DeleteFixtureAsync(binary);
            await DeleteFixtureAsync(binary + ".previous");
        }
    }

    private static async Task DeleteFixtureAsync(string path)
    {
        // A Windows image mapping may survive the exit notification briefly.
        for (var attempt = 0; ; attempt++)
        {
            try { File.Delete(path); return; }
            catch (Exception e) when (OperatingSystem.IsWindows() && attempt < 30 &&
                e is UnauthorizedAccessException or IOException)
            {
                await Task.Delay(100);
            }
        }
    }

    private static async Task CheckAsync(string root, string original, string binary, DirectoryInfo directory)
    {
        var id = Guid.NewGuid();
        var target = new FrpcTarget(FrpcOwner.ServerChild, id.ToString("N"));
        var config = Path.Combine(directory.CreateSubdirectory(target.Service).FullName, "frpc.toml");
        await File.WriteAllTextAsync(config, "serverAddr = \"fixture.example.test\"\nserverPort = 7000\n");
        var trusted = new FrpcExecutable(root);
        var digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(binary)));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        await CheckHostTrustAsync(binary, config, digest, ct);
        using var child = new Process
        {
            StartInfo = new ProcessStartInfo(binary)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                CreateNoWindow = true, ArgumentList = { "-c", config }
            }
        };
        child.StartInfo.Environment["RK_TEST_FRPC_CHILD"] = "1";
        Task<string?> Attest(Process process, string path) => OperatingSystem.IsWindows()
            ? trusted.AttestAsync(process, path, digest, ct)
            : trusted.AttestLinuxChildAsync(process, path, digest, ct);
        if (await trusted.StartVerifiedAsync(child, new string('0', 64), ct))
            throw new Exception("Untrusted executable started");
        try
        {
            if (!(OperatingSystem.IsWindows() ? await trusted.StartVerifiedAsync(child, digest, ct) : child.Start()) ||
                await child.StandardOutput.ReadLineAsync(ct) != "fixture ready" ||
                await Attest(child, binary) == null) throw new Exception("Missing executable proof");
            if ((OperatingSystem.IsLinux()
                    ? await trusted.AttestLinuxChildAsync(child, binary, new string('0', 64), ct)
                    : await trusted.AttestAsync(child, binary, new string('0', 64), ct)) != null)
                throw new Exception("Unexpected executable digest accepted");
            using var reopened = Process.GetProcessById(child.Id);
            if (await Attest(reopened, binary) != null ||
                await Attest(child, binary + ".other") != null ||
                await new FrpcExecutable(root).AttestAsync(child, binary, digest, ct) != null)
                throw new Exception("Replayed executable proof");
            child.StartInfo.ArgumentList[1] = config + ".other";
            if (await Attest(child, binary) != null) throw new Exception("Argument drift ignored");
            child.StartInfo.ArgumentList[1] = config;
            var generation = Guid.NewGuid();
            var source = new FrpcChildSource(directory.FullName, async (requested, token) =>
                requested == id && !token.IsCancellationRequested && await Attest(child, binary) is { } identity
                    ? new FrpcChildLaunch(generation, child.Id, child.StartTime.ToUniversalTime().Ticks, identity, config)
                    : null);
            var sample = await source.SampleAsync(target, ct) ?? throw new Exception("Unobserved fixture child");
            if ((await source.ProjectAsync(sample, RandomNumberGenerator.GetBytes(32), ct))?.ServerPort != 7000)
                throw new Exception("Fixture configuration not observed");
            File.Move(binary, binary + ".previous");
            File.Copy(original, binary);
            if (await source.SampleAsync(target, ct) != null)
                throw new Exception("Byte-identical replacement inherited executable proof");
        }
        finally
        {
            child.StandardInput.Close();
            await child.WaitForExitAsync(ct);
        }
        if (child.ExitCode != 0 || await Attest(child, binary) != null)
            throw new Exception("Exited child still trusted");
        Console.WriteLine("PASS frpc retained process attestation using local test apphost, wrong digest, PID replay, identical replacement and exit.");
    }

    private static async Task CheckHostTrustAsync(string binary, string config, string digest, CancellationToken ct)
    {
        FrpcChildTrust Pin(string value) => new(new()
        {
            ObservedChildPath = binary,
            ObservedChildSha256 = value
        });
        using var child = new Process
        {
            StartInfo = new ProcessStartInfo(binary)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                CreateNoWindow = true, ArgumentList = { "-c", config }
            }
        };
        child.StartInfo.Environment["RK_TEST_FRPC_CHILD"] = "1";
        var trust = Pin(digest.ToLowerInvariant());
        try
        {
            var rejected = false;
            try { await Pin(new string('0', 64)).StartAsync(child, ct); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected) throw new Exception("Wrong host pin accepted.");
            await trust.StartAsync(child, ct);
            if (await child.StandardOutput.ReadLineAsync(ct) != "fixture ready" ||
                await trust.AttestAsync(child, ct) == null ||
                await new FrpcChildTrust(new()).AttestAsync(child, ct) != null)
                throw new Exception("Host child observation did not enforce its own pin.");
            child.StandardInput.Close();
            await child.WaitForExitAsync(ct);
            if (await trust.AttestAsync(child, ct) != null) throw new Exception("Exited child attested.");
        }
        finally
        {
            try { if (!child.HasExited) { child.Kill(true); await child.WaitForExitAsync(); } }
            catch (InvalidOperationException) { }
        }
        Console.WriteLine("PASS production frpc child start and observation share host pin and reject an untrusted image.");
    }
}
