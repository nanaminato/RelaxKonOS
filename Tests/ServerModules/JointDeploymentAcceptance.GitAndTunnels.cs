extern alias modulehelper;

using RelaxKonOS.ServerModule.Tunnels.Contracts;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Tailscale;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Modules;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.DesktopRestore;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Deployment;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Runtime;
using RelaxKonOS.Server.Certificate;
using ApplicationArchiveExecution = RelaxKonOS.Server.ApplicationDeployments.ApplicationArchiveExecution;
using ApplicationDeploymentOptions = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentOptions;
using ApplicationSourceKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationSourceKind;
using ApplicationWorkloadKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationWorkloadKind;
using ArchiveDeploymentPlan = RelaxKonOS.Server.ApplicationDeployments.DeploymentPlan;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

internal static partial class JointDeploymentAcceptance
{
    private static async Task VerifySignedGitAsync(TestHost host, string root)
    {
        using var businessClient = new HttpClient { BaseAddress = new Uri(host.Url) };
        businessClient.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
        var engine = await businessClient.GetFromJsonAsync<GitEngineStatusDto>(GitApiRoutes.EngineStatus, RelaxKonOsJsonOptions.Default);
        Require(engine is { IsAvailable: true, Version.Length: > 0 },
            "the Git endpoint invokes the real local Git CLI through the installed signed execution package");
        using var fixture = new GitFixtureDirectory();
        var worktree = fixture.Root;
        using var inspected = await businessClient.PostAsJsonAsync(GitApiRoutes.ResolveWorktree,
            new GitResolveWorktreeRequest(worktree), RelaxKonOsJsonOptions.Default);
        inspected.EnsureSuccessStatusCode();
        var plain = await inspected.Content.ReadFromJsonAsync<GitResolveResult>(RelaxKonOsJsonOptions.Default);
        Require(plain?.Kind == GitResolveKind.PlainDirectory, "initialization requires a verified ordinary directory");
        using var initialized = await businessClient.PostAsJsonAsync(GitApiRoutes.Init,
            new GitInitRequest(worktree, plain!.DirectoryRevision), RelaxKonOsJsonOptions.Default);
        initialized.EnsureSuccessStatusCode();
        Require((await initialized.Content.ReadFromJsonAsync<GitOperationResult>(RelaxKonOsJsonOptions.Default))?.Success == true,
            "the installed Git package initializes a real temporary worktree through HTTP");
        using var resolution = await businessClient.PostAsJsonAsync(GitApiRoutes.ResolveWorktree,
            new GitResolveWorktreeRequest(worktree), RelaxKonOsJsonOptions.Default);
        resolution.EnsureSuccessStatusCode();
        var repository = (await resolution.Content.ReadFromJsonAsync<GitResolveResult>(RelaxKonOsJsonOptions.Default))!.Worktree!;
        await File.WriteAllTextAsync(Path.Combine(worktree, "joint.txt"), "signed Git deployment");
        using var staged = await businessClient.PostAsJsonAsync(GitApiRoutes.Stage.Replace("{id}", repository.WorktreeRef),
            new GitStageRequest((await businessClient.GetFromJsonAsync<GitStatusDto>(
                GitApiRoutes.Status.Replace("{id}", repository.WorktreeRef), RelaxKonOsJsonOptions.Default))!.Review(["joint.txt"]), ["joint.txt"]), RelaxKonOsJsonOptions.Default);
        staged.EnsureSuccessStatusCode();
        var worktreeStatus = await businessClient.GetFromJsonAsync<GitStatusDto>(GitApiRoutes.Status.Replace("{id}", repository.WorktreeRef),
            RelaxKonOsJsonOptions.Default);
        Require((await staged.Content.ReadFromJsonAsync<GitOperationResult>(RelaxKonOsJsonOptions.Default))?.Success == true
            && worktreeStatus?.Staged is [{ Path: "joint.txt" }], "the joint-installed Git package stages and reads the real Git index");
    }

    private static async Task VerifySignedTunnelsAsync(TestHost host, string root, Func<Guid, bool, Task>? operateWindow = null)
    {
        using var client = new HttpClient { BaseAddress = new Uri(host.Url) };
        using var anonymous = await client.GetAsync(TunnelApiRoutes.Profiles);
        Require(anonymous.StatusCode == System.Net.HttpStatusCode.Unauthorized, "the signed Tunnels routes require authentication");
        client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
        using var profileResponse = await client.PostAsJsonAsync(TunnelApiRoutes.Profiles,
            new UpsertTunnelServerProfileRequest("edge", "frps.example.test", 7000, TunnelAuthKind.None,
                TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null), RelaxKonOsJsonOptions.Default);
        profileResponse.EnsureSuccessStatusCode();
        var profile = (await profileResponse.Content.ReadFromJsonAsync<TunnelServerProfileDto>(RelaxKonOsJsonOptions.Default))!;
        var request = new UpsertTunnelDefinitionRequest(profile.Id, "app",
            TunnelProtocol.Http, "127.0.0.1", 8080, null, null, true, false, false);
        using var rejected = await client.PostAsJsonAsync(TunnelApiRoutes.Tunnels, request, RelaxKonOsJsonOptions.Default);
        using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Require(rejected.StatusCode == System.Net.HttpStatusCode.BadRequest
            && problem.RootElement.GetProperty("problemCode").GetString() == "tunnel.domain_required",
            "the joint-installed signed Tunnels executor rejects a missing domain through authenticated HTTP");
        using var accepted = await client.PostAsJsonAsync(TunnelApiRoutes.Tunnels,
            request with { Domain = "app.example.test" }, RelaxKonOsJsonOptions.Default);
        accepted.EnsureSuccessStatusCode();
        var saved = (await accepted.Content.ReadFromJsonAsync<TunnelDefinitionDto>(RelaxKonOsJsonOptions.Default))!;
        var ownerProfiles = await client.GetFromJsonAsync<TunnelServerProfileDto[]>(TunnelApiRoutes.Profiles, RelaxKonOsJsonOptions.Default);
        Require(ownerProfiles is [var owned] && owned.Id == profile.Id, "the signed Tunnels route reports the saved profile to its owner");
        var applyPath = TunnelApiRoutes.ApplyProfile.Replace("{profileId}", profile.Id.ToString("D"));
        if (OperatingSystem.IsLinux())
        {
            using var apply = await client.PostAsync(applyPath, null);
            apply.EnsureSuccessStatusCode();
            var result = await apply.Content.ReadFromJsonAsync<TunnelOperationResultDto>(RelaxKonOsJsonOptions.Default);
            Require(result is { Succeeded: false, State: TunnelConnectionState.RuntimeUnavailable,
                    ProblemCode: "tunnel.managed_runtime_not_installed" },
                "the signed Tunnels route reports a missing managed FRP runtime before starting a service");
            if (host.Services.GetRequiredService<IPrivilegedOperationTransport>() is UnixSocketPrivilegedOperationTransport)
            {
                var helper = host.Services.GetRequiredService<ManagedRuntimeOperations>();
                var status = await helper.ExecuteAsync(new(ManagedRuntime.Frps, ManagedRuntimeAction.Status));
                Require(status is { Success: true, ComponentProcess: { Running: true } },
                    $"the signed Tunnels test host reads the running FRPS through the production Helper socket: {status.ProblemCode}");
            }
        }

        client.DefaultRequestHeaders.Remove("test-user");
        client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Observer);
        var observerProfiles = await client.GetFromJsonAsync<TunnelServerProfileDto[]>(TunnelApiRoutes.Profiles, RelaxKonOsJsonOptions.Default);
        Require(observerProfiles is [], "the observer can read profiles but cannot see a different account's profile");
        using var forbidden = await client.PostAsJsonAsync(TunnelApiRoutes.Tunnels,
            request with { Domain = "observer.example.test" }, RelaxKonOsJsonOptions.Default);
        Require(forbidden.StatusCode == System.Net.HttpStatusCode.Forbidden, "the observer cannot write a tunnel definition");
        using var forbiddenApply = await client.PostAsync(applyPath, null);
        Require(forbiddenApply.StatusCode == System.Net.HttpStatusCode.Forbidden, "the observer cannot apply a tunnel profile");

        client.DefaultRequestHeaders.Remove("test-user");
        client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.SecondAdmin);
        using var hidden = await client.GetAsync($"{TunnelApiRoutes.Tunnels}/{saved.Id}");
        Require(hidden.StatusCode == System.Net.HttpStatusCode.NotFound, "a different controller cannot read the owner's definition by ID");
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
        Require(await db.TunnelDefinitions.AnyAsync(row => row.Id == saved.Id && row.Domain == "app.example.test")
            && await db.TunnelDefinitions.CountAsync() == 1,
            "the signed Tunnels path saves only the valid definition to SQLite");

        if (host.Services.GetRequiredService<IPrivilegedOperationTransport>() is UnixSocketPrivilegedOperationTransport
            && Environment.GetEnvironmentVariable("RK_TEST_FRP_HOST_ARCHIVE") is { Length: > 0 } managedArchive)
        {
            await using var input = File.OpenRead(managedArchive);
            var installed = await host.Services.GetRequiredService<IRuntimeManager>()
                .InstallManagedFrpcFromArchiveAsync("v0.71.0", input, input.Length, new FrpAcceptanceProgress(), default);
            Require(installed.Succeeded, $"the managed FRP archive is installed through the production Helper: {installed.ProblemCode}");
            client.DefaultRequestHeaders.Remove("test-user");
            client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
            await VerifyLiveFrpAsync(client, executable: null, port: 17099,
                managedHelper: host.Services.GetRequiredService<ManagedRuntimeOperations>(), operateWindow: operateWindow);
        }

        if (Environment.GetEnvironmentVariable("RK_TEST_FRPC") is { Length: > 0 } executable)
        {
            var execution = host.Services.GetRequiredService<RelaxKonOS.ServerModule.Tunnels.Contracts.ITunnelExecution>();
            var path = Path.Combine(root, "frpc.toml");
            await File.WriteAllTextAsync(path, execution.GenerateConfiguration(profile, [saved], null));
            var start = new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(executable)) { UseShellExecute = false };
            start.ArgumentList.Add("verify");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(path);
            using var frpc = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("frpc could not start.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await frpc.WaitForExitAsync(timeout.Token); }
            finally { if (!frpc.HasExited) frpc.Kill(); }
            Require(frpc.ExitCode == 0, "real frpc verifies the configuration generated by the joint-installed signed Tunnels executor");
            if (Environment.GetEnvironmentVariable("RK_TEST_FRPS_PORT") is { Length: > 0 } port)
            {
                client.DefaultRequestHeaders.Remove("test-user");
                client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
                await VerifyLiveFrpAsync(client, executable, int.Parse(port, System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }

    private sealed class FrpAcceptanceProgress : IInstallationProgress
    {
        public Guid OperationId { get; } = Guid.NewGuid();
        public Task ReportAsync(InstallationProgress progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static async Task UseInstalledTunnelWindowAsync(ApplicationManager apps,
        RelaxKonOS.WindowManager.WindowManager windows, Guid profileId, bool start)
    {
        var appId = new AppId("relaxkonos.tunnels");
        if (start) Require(apps.Launch(appId), "the installed Tunnels application accepts a launch request");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var window = windows.Windows.SingleOrDefault(item => item.Info.OwnerAppId == appId);
            if (window?.View.Content is Avalonia.Controls.Control { DataContext: { } model })
            {
                var type = model.GetType();
                if (type.GetProperty("Profiles")?.GetValue(model) is IEnumerable<TunnelServerProfileDto> profiles
                    && profiles.FirstOrDefault(item => item.Id == profileId) is { } profile
                    && type.GetProperty(start ? "ApplySelectedCommand" : "StopSelectedCommand")?.GetValue(model)
                        is System.Windows.Input.ICommand command)
                {
                    type.GetProperty("SelectedProfile")!.SetValue(model, profile);
                    if (command.CanExecute(null))
                    {
                        if (!start)
                            type.GetProperty("RequestConfirmationAsync")!.SetValue(model,
                                (Func<string, string, Task<bool>>)((_, message) => Task.FromResult(message.Contains(profile.Name, StringComparison.Ordinal))));
                        // The installed package loads its own MVVM assembly.
                        command.Execute(null);
                        if (command.GetType().GetProperty("ExecutionTask")?.GetValue(command) is not Task execution)
                            throw new InvalidOperationException("The Tunnels window command did not expose its execution task.");
                        await execution.WaitAsync(timeout.Token);
                        if (!start) windows.ForceClose(window);
                        return;
                    }
                }
            }
            await Task.Delay(50, timeout.Token);
        }
    }

    private static async Task VerifyLiveFrpAsync(HttpClient client, string? executable, int port,
        ManagedRuntimeOperations? managedHelper = null, Func<Guid, bool, Task>? operateWindow = null)
    {
        var mode = executable is null ? TunnelRuntimeMode.Managed : TunnelRuntimeMode.External;
        const string fixtureToken = "isolated-acceptance-token";
        var profileRequest = new UpsertTunnelServerProfileRequest("local-live", "127.0.0.1", port,
            managedHelper is null ? TunnelAuthKind.None : TunnelAuthKind.Token, TunnelTlsMode.Default, mode,
            executable is null ? null : Path.GetFullPath(executable));
        using var response = await client.PostAsJsonAsync(TunnelApiRoutes.Profiles, profileRequest, RelaxKonOsJsonOptions.Default);
        response.EnsureSuccessStatusCode();
        var profile = (await response.Content.ReadFromJsonAsync<TunnelServerProfileDto>(RelaxKonOsJsonOptions.Default))!;
        if (managedHelper is not null)
        {
            var secretPath = TunnelApiRoutes.ProfileSecret.Replace("{profileId}", profile.Id.ToString("D"));
            using var secret = await client.PutAsJsonAsync(secretPath, new SetTunnelProfileTokenRequest(fixtureToken, profile.Revision),
                RelaxKonOsJsonOptions.Default);
            secret.EnsureSuccessStatusCode();
        }
        using var backend = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        backend.Start();
        var localPort = ((System.Net.IPEndPoint)backend.LocalEndpoint).Port;
        using var reservation = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        reservation.Start();
        var remotePort = ((System.Net.IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        if (managedHelper is not null)
        {
            var server = await managedHelper.ExecuteAsync(new(ManagedRuntime.Frps, ManagedRuntimeAction.Start, "v0.71.0",
                Server: new("127.0.0.1", port, [new(remotePort, remotePort)], null, null, false, fixtureToken,
                    false, "127.0.0.1", null, null, null), AppliedIdentity: "2"));
            Require(server.Success, $"the FRPS fixture accepts the isolated proxy port: {server.ProblemCode}");
        }
        using var definition = await client.PostAsJsonAsync(TunnelApiRoutes.Tunnels,
            new UpsertTunnelDefinitionRequest(profile.Id, "loopback-probe", TunnelProtocol.Tcp, "127.0.0.1",
                localPort, remotePort, null, true, false, false), RelaxKonOsJsonOptions.Default);
        definition.EnsureSuccessStatusCode();
        var applyPath = TunnelApiRoutes.ApplyProfile.Replace("{profileId}", profile.Id.ToString("D"));
        var stopPath = TunnelApiRoutes.StopProfile.Replace("{profileId}", profile.Id.ToString("D"));
        var logPath = TunnelApiRoutes.ProfileLogs.Replace("{profileId}", profile.Id.ToString("D"));
        try
        {
            if (operateWindow is not null)
                await operateWindow(profile.Id, true);
            else
            {
                using var applied = await client.PostAsync(applyPath, null);
                applied.EnsureSuccessStatusCode();
                var result = await applied.Content.ReadFromJsonAsync<TunnelOperationResultDto>(RelaxKonOsJsonOptions.Default);
                Require(result?.Succeeded == true, $"the signed Tunnels route starts real {mode} frpc: {result?.ProblemCode}");
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (managedHelper is null)
            {
                while (true)
                {
                    var logs = await client.GetFromJsonAsync<TunnelLogEntryDto[]>(logPath, RelaxKonOsJsonOptions.Default, timeout.Token);
                    if (logs?.Any(log => log.Message.Contains("start proxy success", StringComparison.OrdinalIgnoreCase)) == true) break;
                    await Task.Delay(100, timeout.Token);
                }
            }
            else
            {
                while (true)
                {
                    var status = await managedHelper.ExecuteAsync(new(ManagedRuntime.Frpc, ManagedRuntimeAction.Status,
                        ProfileId: profile.Id), timeout.Token);
                    Require(status.Success, $"the production Helper returns managed FRPC status: {status.ProblemCode}");
                    if (status.ComponentProcess is { Running: true, Login: FrpcLoginState.Connected, AppliedIdentity.Length: 64 })
                        break;
                    await Task.Delay(100, timeout.Token);
                }
            }
            using var forwarded = new System.Net.Sockets.TcpClient();
            await forwarded.ConnectAsync(System.Net.IPAddress.Loopback, remotePort, timeout.Token);
            var payload = "signed-tunnels-probe"u8.ToArray();
            await forwarded.GetStream().WriteAsync(payload, timeout.Token);
            using var received = await backend.AcceptTcpClientAsync(timeout.Token);
            var buffer = new byte[payload.Length];
            await received.GetStream().ReadExactlyAsync(buffer, timeout.Token);
            Require(buffer.AsSpan().SequenceEqual(payload), "real frpc and frps forward the exact payload to the loopback backend");
            await received.GetStream().WriteAsync(buffer, timeout.Token);
            Array.Clear(buffer);
            await forwarded.GetStream().ReadExactlyAsync(buffer, timeout.Token);
            Require(buffer.AsSpan().SequenceEqual(payload), "the loopback backend reply returns through the same FRP connection");
        }
        finally
        {
            if (operateWindow is not null)
                await operateWindow(profile.Id, false);
            else
            {
                using var stopped = await client.PostAsync(stopPath, null);
                stopped.EnsureSuccessStatusCode();
                var result = await stopped.Content.ReadFromJsonAsync<TunnelOperationResultDto>(RelaxKonOsJsonOptions.Default);
                Require(result is { Succeeded: true, State: TunnelConnectionState.Disconnected }, $"Core stops the {mode} FRP session");
            }
        }
        using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var probe = new System.Net.Sockets.TcpClient();
            try { await probe.ConnectAsync(System.Net.IPAddress.Loopback, remotePort, stopTimeout.Token); }
            catch (System.Net.Sockets.SocketException error) when (error.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused)
            {
                Console.WriteLine($"PASS: stopping the {mode} session releases the frps proxy listener");
                break;
            }
            await Task.Delay(100, stopTimeout.Token);
        }
    }
}
