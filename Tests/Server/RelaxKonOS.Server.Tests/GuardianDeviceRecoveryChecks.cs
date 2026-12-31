using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Principal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Startup;

internal static class GuardianDeviceRecoveryChecks
{
    private sealed class NoElevation : IHostAdministratorAuthenticator
    {
        public HostAdministratorAuthenticationResult Authenticate(string currentUsername, string? administratorUsername, string? password)
            => throw new InvalidOperationException("Recovery must never request elevation.");
    }

    public static async Task RunAsync(string executable, string[] addresses)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var emulator = addresses is ["--emulator-picker"];
        if (emulator && (!Console.IsInputRedirected || !Console.IsOutputRedirected))
            throw new ArgumentException("Use the isolated picker test driver.");
        var device = addresses.Length == 2 || emulator;
        if (!emulator && addresses.Length != 0 && (!device || addresses[0] == addresses[1]))
            throw new ArgumentException("Supply separate host and tablet addresses.");
        var listen = device && !emulator ? SubscriptionRecoveryChecks.PrivateAddress(addresses[0]) : IPAddress.Loopback;
        var peer = device && !emulator ? SubscriptionRecoveryChecks.PrivateAddress(addresses[1]) : IPAddress.Loopback;
        using var current = WindowsIdentity.GetCurrent();
        var owner = current.Name;
        var sid = current.User!.Value;
        var root = Directory.CreateTempSubdirectory("rk-guardian-recovery-");
        var children = new List<Process>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var keyFile = Path.Combine(root.FullName, "operator.key");
        var host = Guid.NewGuid();
        var subject = Guid.NewGuid();
        var review = Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid().ToString("D");
        var definition = new ProcessDefinitionDto(id, "Review " + id, Path.Combine(Environment.SystemDirectory, "whoami.exe"),
            ["/user"], root.FullName, EnabledOnBoot: false, RunAs: owner, RunAsIdentity: sid);
        var backupRoute = ProcessGuardianApiRoutes.Backup.Replace("{id}", id);
        int exports = 0, imports = 0, reads = 0;
        try
        {
            await File.WriteAllBytesAsync(keyFile, RandomNumberGenerator.GetBytes(32), ct);
            var original = await AgentAsync("original", true);
            var fresh = await AgentAsync("fresh", false);
            if ((await fresh.ListWorkloadsAsync(ct)).Count != 0) throw new InvalidOperationException("Target is not empty.");
            await using var source = await StartAsync(original, true);
            await using var target = await StartAsync(fresh, false);
            var from = new Uri(source.Urls.Single());
            var to = new Uri(target.Urls.Single());
            if (device)
            {
                Console.WriteLine($"READY {id} {from.Port} {to.Port} {review}");
                var command = await Task.Run(Console.ReadLine).WaitAsync(ct);
                if (command == null) throw new EndOfStreamException("Recovery test interrupted.");
                if (command != "DONE") throw new InvalidOperationException("Interrupted.");
            }
            else
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                using var forbidden = await client.PostAsync(new Uri(from, backupRoute), null, ct);
                if (forbidden.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException("Missing bearer accepted.");
                client.DefaultRequestHeaders.Authorization = new("Bearer", "review-" + review);
                using var export = await client.PostAsync(new Uri(from, backupRoute), null, ct);
                var backup = await export.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GuardianBackup>(ct);
                var restore = new Uri(to, ProcessGuardianApiRoutes.Restore);
                using var imported = await client.PostAsJsonAsync(restore, backup, ct);
                if ((await imported.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GuardianRestoreReceipt>(ct))?.WorkloadId != id)
                    throw new InvalidOperationException("Unexpected receipt.");
                using var repeated = await client.PostAsJsonAsync(restore, backup, ct);
                if (repeated.StatusCode != HttpStatusCode.Conflict) throw new InvalidOperationException("Duplicate restore accepted.");
                using var read = await client.GetAsync(new Uri(to, ProcessGuardianApiRoutes.Workloads), ct);
                read.EnsureSuccessStatusCode();
            }
            await source.StopAsync(ct);
            await target.StopAsync(ct);
            var persisted = await fresh.GetDefinitionAsync(id, ct);
            if (exports != 1 || imports != (device ? 1 : 2) || reads < 1 ||
                !persisted.Success || JsonSerializer.Serialize(persisted.Definition) != JsonSerializer.Serialize(definition) ||
                await fresh.ListWorkloadsAsync(ct) is not [{ DesiredState: "Stopped", ActualState: "Stopped",
                    ProcessId: null, EnabledOnBoot: false, RestartCount: 0 } workload] || workload.Id != id)
                throw new InvalidOperationException("Guardian recovery definition, request count or stopped state mismatch.");
            Console.WriteLine($"PASS {(device ? "device" : "loopback")} guardian recovery across two isolated Agents, restored once and stopped.");
        }
        finally
        {
            foreach (var child in children)
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
                child.Dispose();
            }
            root.Delete(recursive: true);
        }

        async Task<IProcessGuardianService> AgentAsync(string name, bool seed)
        {
            var folder = root.CreateSubdirectory(name);
            var (start, options) = GuardianReadChecks.AgentStart(executable, folder);
            if (seed) await File.WriteAllTextAsync(Path.Combine(folder.FullName, "workloads.json"),
                JsonSerializer.Serialize(new[] { definition }, RelaxKonOsJsonOptions.Default), ct);
            start.RedirectStandardOutput = true;
            var agent = Process.Start(start) ?? throw new InvalidOperationException("Agent start failed.");
            children.Add(agent);
            agent.BeginOutputReadLine();
            var service = new NamedPipeProcessGuardianService(options);
            while (!(await service.GetStatusAsync(ct)).IsRunning)
            {
                if (agent.HasExited) throw new InvalidOperationException("Agent exited.");
                await Task.Delay(100, ct);
            }
            return service;
        }

        async Task<WebApplication> StartAsync(IProcessGuardianService service, bool source)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root.FullName });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://{listen}:0");
            builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = GuardianBackup.MaximumBytes * 2);
            var user = Guid.NewGuid();
            var users = new InMemoryUserRepository();
            users.Add(new() { Id = user, Username = owner, Platform = HostPlatformKind.Windows, PlatformIdentity = sid });
            builder.Services.AddSingleton<IUserRepository>(users);
            var binding = $"BusinessRecovery:Subjects:Windows:{sid}:";
            builder.Configuration["BusinessRecovery:HostId"] = host.ToString("D");
            builder.Configuration[binding + "Username"] = owner;
            builder.Configuration[binding + "SubjectId"] = subject.ToString("D");
            builder.Configuration[binding + "KeyFile"] = keyFile;
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>(
                "test", settings => settings.ClaimsIssuer = user.ToString("D"));
            builder.Services.AddAuthorization(options =>
                AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
            builder.Services.AddSingleton(service);
            builder.Services.AddSingleton<IUserExecutionContextResolver>(new ArchiveContexts(new UserExecutionContext(
                user, new(HostPlatformKind.Windows, sid, owner, root.FullName))));
            builder.Services.AddSingleton<IRunAsAuthorizationService>(new RunAsAuthorizationService(
                new WindowsLogonProvider(), new ArchiveSystemMode(), new NoElevation()));
            builder.Services.AddSingleton<INativeServiceAdapter>(_ => throw new NotSupportedException());
            builder.Services.AddSingleton<IGuardianAgentInstaller>(_ => throw new NotSupportedException());
            builder.Services.AddSingleton<IHostElevationSessionStore>(_ => throw new NotSupportedException());
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                var request = context.Request;
                var allowed = context.Connection.RemoteIpAddress?.Equals(peer) == true &&
                    request.Headers.Authorization.ToString() == "Bearer review-" + review &&
                    !request.Headers.ContainsKey("X-Test-Role") && !request.QueryString.HasValue;
                if (allowed && source && request.Method == "POST" && request.Path.Value == backupRoute)
                    Interlocked.Increment(ref exports);
                else if (allowed && !source && request.Method == "POST" && request.Path.Value == ProcessGuardianApiRoutes.Restore)
                    Interlocked.Increment(ref imports);
                else if (allowed && !source && request.Method == "GET" && request.Path.Value == ProcessGuardianApiRoutes.Workloads)
                    Interlocked.Increment(ref reads);
                else
                {
                    context.Response.StatusCode = 403;
                    return;
                }
                request.Headers["X-Test-Role"] = "controller";
                await next();
            });
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapProcessGuardianEndpoints();
            await app.StartAsync(ct);
            return app;
        }
    }
}
