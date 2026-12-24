using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.PortForwarding;
using System.Security.Cryptography;

internal static class PortForwardRuntimeChecks
{
    public static async Task RunAsync()
    {
        string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing runtime test environment: " + name);
        var host = Required("RK_FORWARD_TEST_HOST");
        var user = Required("RK_FORWARD_TEST_USER");
        var password = Required("RK_FORWARD_TEST_PASSWORD");
        var fingerprint = Required("RK_FORWARD_TEST_TLS_SHA256");
        var directory = Path.Combine(Path.GetTempPath(), "rk-forward-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "settings.json");
        using var service = new PortForwardingService(null!, new PortForwardingSettingsStore(path));
        System.Diagnostics.Process? child = null;
        service.CreateProcess = start => child = new System.Diagnostics.Process { StartInfo = start };
        PortForwardInfo? forward = null;
        try
        {
            var sshPort = ReadPort("RK_FORWARD_TEST_SSH_PORT", 22);
            var targetPort = ReadPort("RK_FORWARD_TEST_TARGET_PORT", 5000);
            service.SaveSettings(new PortForwardingSettings(host, user, sshPort));
            forward = await service.StartAsync(new("localhost", targetPort, "https", 17500), password);
            password = string.Empty;
            using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate is not null
                    && certificate.GetCertHashString(HashAlgorithmName.SHA256).Equals(fingerprint, StringComparison.OrdinalIgnoreCase) };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
            Exception? last = null;
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Head, forward.LocalUri);
                    using var response = await http.SendAsync(request);
                    Console.WriteLine("PASS: Real SSH forward reached the fingerprint-verified server (HTTP " + (int)response.StatusCode + ").");
                    last = null; break;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                { last = ex; await Task.Delay(250); }
            }
            if (last is not null) throw new InvalidOperationException("Real SSH forward did not become reachable.", last);
            var dropFile = Environment.GetEnvironmentVariable("RK_FORWARD_TEST_DROP_FILE");
            if (Environment.GetEnvironmentVariable("RK_FORWARD_TEST_DROP_CHILD") == "1" || !string.IsNullOrEmpty(dropFile))
            {
                if (!string.IsNullOrEmpty(dropFile)) File.WriteAllText(dropFile, "");
                else (child ?? throw new InvalidOperationException("Missing test SSH process.")).Kill();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (service.List().Any(item => item.Id == forward.Id))
                    await Task.Delay(50, timeout.Token);
                using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, forward.LocalPort);
                listener.Start();
                Console.WriteLine("PASS: Unexpected SSH disconnect removed the forward from the running list.");
            }
        }
        finally
        {
            password = string.Empty;
            if (forward is not null) await service.RemoveAsync(forward.Id);
            if (service.List().Count != 0) throw new Exception("Runtime test left a forward registered.");
            File.Delete(path);
            Directory.Delete(directory);
        }
        Console.WriteLine("PASS: Real SSH forward removed and isolated settings cleaned.");
    }
    private static int ReadPort(string name, int fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : fallback;
}
