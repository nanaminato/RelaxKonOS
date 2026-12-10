using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static partial class ProxyAuthenticatedPublicationChecks
{
    private static async Task<ProxyOperationDto> WaitForTerminalAsync(HttpClient client, Guid id, CancellationToken ct)
    {
        while (true)
        {
            var receipt = await ReadAsync(client, id, ct);
            if (receipt.State is ProxyOperationState.Succeeded or ProxyOperationState.Failed) return receipt;
            await Task.Delay(40, ct);
        }
    }

    internal static LoginRequest ReadLogin()
    {
        try
        {
            using var input = JsonDocument.Parse(Console.ReadLine() ?? "");
            var identifier = input.RootElement.GetProperty("identifier").GetString();
            var password = input.RootElement.GetProperty("password").GetString();
            if (!string.IsNullOrEmpty(identifier) && !string.IsNullOrEmpty(password))
                return new LoginRequest(identifier, password, ClientPlatformKind.Linux, "Isolated Proxy acceptance", "0.2.2");
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException) { }
        throw new InvalidOperationException("Missing or malformed PAM fixture input.");
    }

    private static async Task<string> ReadNativePidAsync() => (await SingBoxOperations.RunAsync("/usr/bin/systemctl",
        ["show", LinuxSingBoxArchiveHost.Unit, "--property=MainPID", "--value"])).Trim();

    internal static async Task SeedCertificateAsync(string contentRoot, ProxyServerInbound inbound, ProxyServerTlsMaterial tls)
    {
        var id = inbound.CertificateId!.Value;
        var path = Directory.CreateDirectory(Path.Combine(contentRoot, "certificate-fixture", id.ToString("D"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(path, "nginx-fullchain.pem"), tls.CertificatePem);
        var key = Path.Combine(path, "nginx-private.key");
        await File.WriteAllTextAsync(key, tls.PrivateKeyPem);
        File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var now = DateTimeOffset.UtcNow;
        var metadata = new StoredCertificate(id, tls.Version, inbound.ServerName, [inbound.ServerName], CertificateChallengeType.WebRootHttp01,
            CertificateKeyAlgorithm.Rsa2048, null, null, null, now.AddMinutes(-10), now.AddMinutes(30), CertificateStatus.Active,
            now, now, null, null, null, null, null, CertificateKind.SelfSigned);
        await File.WriteAllTextAsync(Path.Combine(path, "current.json"), JsonSerializer.Serialize(metadata, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    internal static Process Start(ProcessStartInfo start, Action<string>? onError = null, Action<string>? onOutput = null)
    {
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the authenticated Server.");
        if (onError is not null)
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is { } line) onError(line);
            };
        if (onOutput is not null)
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data is { } line) onOutput(line);
            };
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        return process;
    }

    internal static async Task SignalShutdownAsync(Process process, HttpClient http, Task stopping, CancellationToken ct)
    {
        await NativeRuntimeProcess.RunAsync("/usr/bin/kill",
            ["-TERM", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)], 256);
        await stopping.WaitAsync(ct);
        while (!process.HasExited)
        {
            try { using var health = await http.GetAsync(ManagedServiceChecks.FullServerUrl + "/healthz", ct); }
            catch (HttpRequestException) { return; }
            await Task.Delay(50, ct);
        }
    }

    internal static async Task StopAsync(Process process)
    {
        if (!process.HasExited) process.Kill();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    internal static async Task<HttpClient> ConnectAsync(Process process, LoginRequest login, CancellationToken ct)
    {
        var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(ManagedServiceChecks.FullServerUrl) };
        try
        {
            while (!process.HasExited)
            {
                try { using var health = await client.GetAsync("/healthz", ct); if (health.IsSuccessStatusCode) break; }
                catch (HttpRequestException) { }
                await Task.Delay(50, ct);
            }
            if (process.HasExited) throw new InvalidOperationException($"Authenticated Server exited with code {process.ExitCode}.");
            using var response = await client.PostAsJsonAsync("/api/v1.0/auth/login", login, ct);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Production PAM login returned HTTP {(int)response.StatusCode}.");
            var session = await response.Content.ReadFromJsonAsync<LoginResponse>(RelaxKonOsJsonOptions.Default, ct);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session!.Tokens.AccessToken);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<Guid> SubmitAsync(HttpClient client, string route, string key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Headers.Add("Idempotency-Key", key);
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.Accepted) throw new InvalidOperationException($"{route} returned HTTP {(int)response.StatusCode}.");
        return (await response.Content.ReadFromJsonAsync<ProxyOperationAcceptedDto>(RelaxKonOsJsonOptions.Default, ct))!.OperationId;
    }

    private static async Task<ProxyOperationDto> ReadAsync(HttpClient client, Guid operation, CancellationToken ct) =>
        (await client.GetFromJsonAsync<ProxyOperationDto>($"{ProxyServerRoutes.Root}/operations/{operation:D}", RelaxKonOsJsonOptions.Default, ct))!;

    internal sealed class ReplyRelay : IAsyncDisposable
    {
        private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly CancellationTokenSource stopping;
        private readonly Task run;
        private readonly string upstream;
        private readonly Func<string?, Guid, bool> hold;
        private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string Path { get; }
        internal TaskCompletionSource<Guid> Committed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ReplyRelay(string path, string upstream, CancellationToken ct, Func<string?, Guid, bool>? hold = null,
            bool holdConfirmedSquidRollback = false, Action<JsonElement>? observeTerminal = null)
        {
            Path = path; this.upstream = upstream;
            this.hold = hold ?? ((operation, _) => operation == "ProxyServerApply");
            this.holdConfirmedSquidRollback = holdConfirmedSquidRollback;
            this.observeTerminal = observeTerminal;
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);
            listener.Listen(16);
            stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
            run = RunAsync();
        }

        internal void ReleaseHeldResponse() => release.TrySetResult(true);
        internal void DropHeldResponse() => release.TrySetResult(false);

        private readonly bool holdConfirmedSquidRollback;
        private readonly Action<JsonElement>? observeTerminal;

        private async Task RunAsync()
        {
            var calls = new List<Task>();
            try { while (!stopping.IsCancellationRequested) calls.Add(ForwardAsync(await listener.AcceptAsync(stopping.Token), stopping.Token)); }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            await Task.WhenAll(calls);
        }

        private async Task ForwardAsync(Socket downstream, CancellationToken ct)
        {
            using (downstream)
            using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                try
                {
                    using var client = new NetworkStream(downstream);
                    var hello = await ReadFrameAsync(client, ct);
                    if (hello is null) return;
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(upstream), ct);
                    using var helper = new NetworkStream(socket);
                    await PrivilegedHelperSocketFraming.WriteAsync(helper, hello, ct);
                    await PrivilegedHelperSocketFraming.WriteAsync(client, (await ReadFrameAsync(helper, ct))!, ct);
                    var request = await ReadFrameAsync(client, ct);
                    if (request is null) return;
                    using var command = JsonDocument.Parse(request);
                    var operation = command.RootElement.GetProperty("operation").GetString();
                    var held = command.RootElement.TryGetProperty("operationId", out var value)
                        && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && hold(operation, id);
                    await PrivilegedHelperSocketFraming.WriteAsync(helper, request, ct);
                    while (await ReadFrameAsync(helper, ct) is { } response)
                    {
                        using var frame = JsonDocument.Parse(response);
                        var terminal = frame.RootElement.GetProperty("Type").GetString() == "result";
                        if (held && terminal) observeTerminal?.Invoke(frame.RootElement.GetProperty("Result"));
                        if (held && terminal && Confirmed(frame.RootElement.GetProperty("Result")))
                        {
                            Committed.TrySetResult(command.RootElement.GetProperty("operationId").GetGuid());
                            if (!await release.Task.WaitAsync(ct)) return;
                        }
                        await PrivilegedHelperSocketFraming.WriteAsync(client, response, ct);
                        if (terminal) return;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (IOException) when (ct.IsCancellationRequested) { }
            }
        }

        private bool Confirmed(JsonElement result) => result.GetProperty("success").GetBoolean()
            || holdConfirmedSquidRollback && result.TryGetProperty("squidPublicationReceipt", out var receipt)
                && receipt.ValueKind == JsonValueKind.Object;

        private static Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken ct) =>
            PrivilegedHelperSocketFraming.ReadAsync(stream, PrivilegedHelperTransportProtocol.MaximumFrameBytes, ct);

        public async ValueTask DisposeAsync()
        {
            await stopping.CancelAsync();
            try { await run; }
            finally { listener.Dispose(); stopping.Dispose(); File.Delete(Path); }
        }
    }
}
