using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;

internal static class ObservationAuthorizationChecks
{
    internal static InMemorySessionRepository RegisterLogin(IServiceCollection services, Guid user, Guid workspace,
        Guid device, Guid login)
    {
        var sessions = new InMemorySessionRepository();
        sessions.Add(new() { Id = login, UserId = user, WorkspaceId = workspace, DeviceId = device,
            AuthenticationMethod = "system", Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active });
        services.AddSingleton<ISessionRepository>(sessions);
        return sessions;
    }

    internal static ClaimsIdentity AsController(ClaimsPrincipal principal)
    {
        var identity = new ClaimsIdentity(principal.Identity!);
        identity.RemoveClaim(identity.FindFirst("role")!);
        identity.AddClaim(new("role", "controller"));
        return identity;
    }

    internal static async Task RunAsync()
    {
        await GitWorktreeReferenceChecks.RunAsync();
        var users = new InMemoryUserRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserRepository>(users);
        var sessions = new InMemorySessionRepository();
        services.AddSingleton<ISessionRepository>(sessions);
        services.AddSingleton<SessionValidityService>();
        services.AddAuthorization(options =>
        {
            RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true);
            options.AddPolicy(RuntimeCatalogEndpoints.ReadPolicy, p => p.RequireClaim("role", "observer"));
            foreach (var policy in new[] { FileAuthorizationPolicies.Read, FileAuthorizationPolicies.List, FileAuthorizationPolicies.Manage })
                options.AddPolicy(policy, p => p.RequireClaim(RelaxKonOsAuthSchemes.ScopeClaim, FileAuthorizationPolicies.ScopeForPolicy(policy)));
        });
        using var provider = services.BuildServiceProvider();
        var factory = new ObservationScopeFactory(provider.GetRequiredService<IAuthorizationService>(),
            new UploadSessionChecks.SystemMode(), provider.GetRequiredService<SessionValidityService>(), new Resolver(user.Id));
        var identity = new ClaimsIdentity("test");
        var principal = new ClaimsPrincipal(identity);
        identity.AddClaims([new("sub", user.Id.ToString()), new("workspace_id", Guid.NewGuid().ToString()),
            new("device_id", Guid.NewGuid().ToString()), new("security_version", "1")]);
        var reads = 0;
        Task<IResult> Read(ObservationPolicy policy, bool revoke = false, CancellationToken ct = default) =>
            factory.ReadAsync(new DefaultHttpContext { User = principal }, policy, (_, scope, _) =>
            {
                reads++;
                if (scope.Policy != policy || scope.SubjectId != user.Id || policy.EffectiveUser != (scope.Execution is not null))
                    throw new Exception("Wrong read scope");
                if (revoke) { user.SecurityVersion++; users.Update(user); }
                return Task.FromResult(Results.Ok(42));
            }, ct);

        identity.AddClaims([new(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType),
            new(RelaxKonOsAuthSchemes.ScopeClaim, FileAuthorizationPolicies.ScopeForPolicy(FileAuthorizationPolicies.List)),
            new("app_id", "test"), new("role", "observer")]);
        if (await Read(ObservationPolicy.Components) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Docker) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Tunnels) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Databases) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Squid) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Tailscale) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Firewall) is not ForbidHttpResult ||
            await Read(ObservationPolicy.FileJobs) is not ForbidHttpResult ||
            await Read(ObservationPolicy.ReadFile) is not ForbidHttpResult || reads != 0)
            throw new Exception("A file token escaped its scope");
        if (await Read(ObservationPolicy.ListFiles) is not ForbidHttpResult || reads != 0)
            throw new Exception("A capability without its issuing login was accepted.");
        identity.AddClaims([new("sid", Guid.NewGuid().ToString()), new("amr", "system")]);
        var login = sessions.Add(new() { Id = Guid.Parse(identity.FindFirst("sid")!.Value), UserId = user.Id,
            WorkspaceId = Guid.Parse(identity.FindFirst("workspace_id")!.Value),
            DeviceId = Guid.Parse(identity.FindFirst("device_id")!.Value),
            AuthenticationMethod = "system", Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active });
        if (await Read(ObservationPolicy.ListFiles) is not Ok<int> || reads != 1)
            throw new Exception("Bound list-only capability denied.");
        login.Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Expired;
        sessions.Update(login);
        if (await Read(ObservationPolicy.ListFiles) is not ForbidHttpResult || reads != 1)
            throw new Exception("Expired file capability reached the provider.");
        Console.WriteLine("PASS file capability requires the original active login, list only, revoked before dispatch.");

        identity.RemoveClaim(identity.FindFirst(RelaxKonOsAuthSchemes.TokenTypeClaim));
        identity.AddClaim(new("auth_time", "1"));
        var readClaim = new Claim(RelaxKonOsAuthSchemes.ScopeClaim, FileAuthorizationPolicies.ScopeForPolicy(FileAuthorizationPolicies.Read));
        identity.AddClaim(readClaim);
        var manage = FileAuthorizationPolicies.ScopeForPolicy(FileAuthorizationPolicies.Manage);
        identity.AddClaim(new(RelaxKonOsAuthSchemes.ScopeClaim, manage));
        ObservationPolicy[] policies = [ObservationPolicy.Components, ObservationPolicy.Installation,
            ObservationPolicy.Firewall, ObservationPolicy.Tunnels, ObservationPolicy.Databases, ObservationPolicy.Squid,
            ObservationPolicy.Tailscale, ObservationPolicy.Docker, ObservationPolicy.Smb, ObservationPolicy.Nginx,
            ObservationPolicy.Guardian, ObservationPolicy.Deployment, ObservationPolicy.Publication, ObservationPolicy.WebServers,
            ObservationPolicy.ReadFile, ObservationPolicy.ListFiles, ObservationPolicy.FileJobs];
        foreach (var policy in policies)
        {
            var calls = 0;
            Task<IResult> Check() => factory.ReadAsync(new DefaultHttpContext { User = principal }, policy,
                (_, _, _) =>
                {
                    calls++;
                    login.Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Expired;
                    sessions.Update(login);
                    return Task.FromResult(Results.Ok(42));
                }, default);
            foreach (var status in new[] { RelaxKonOS.Protocol.Workspace.SessionStatus.Expired,
                RelaxKonOS.Protocol.Workspace.SessionStatus.Disconnected, RelaxKonOS.Protocol.Workspace.SessionStatus.Created })
            {
                login.Status = status;
                sessions.Update(login);
                if (await Check() is not ForbidHttpResult || calls != 0)
                    throw new Exception($"Inactive {status} reached {policy.ReadPolicy}");
            }
            login.Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active;
            sessions.Update(login);
            if (await Check() is not ForbidHttpResult || calls != 1)
                throw new Exception($"Revocation during {policy.ReadPolicy} did not withhold the response or the active login was denied.");
        }
        login.Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active;
        sessions.Update(login);
        identity.RemoveClaim(identity.FindFirst(c => c.Type == readClaim.Type && c.Value == readClaim.Value)!);
        identity.RemoveClaim(identity.Claims.Single(c => c.Type == RelaxKonOsAuthSchemes.ScopeClaim && c.Value == manage));
        Console.WriteLine($"PASS {policies.Length} observation policies refused inactive logins before I/O and expiration during I/O.");

        try
        {
            await Read(ObservationPolicy.Components, ct: new CancellationToken(true));
            throw new Exception("Cancelled observation published");
        }
        catch (OperationCanceledException) { }
        var observerRole = identity.FindFirst("role")!;
        identity.RemoveClaim(observerRole);
        if (await Read(ObservationPolicy.Firewall) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Docker) is not ForbidHttpResult || reads != 1)
            throw new Exception("Docker inventory invoked without a role");
        identity.AddClaim(observerRole);
        var firewallScope = await factory.CreateAsync(principal, ObservationPolicy.Firewall, default)
            ?? throw new Exception("Firewall observer denied");
        await FirewallRuleObservationChecks.RunAsync(firewallScope);
        await FirewallObservationHttpChecks.RunAsync(factory, principal);
        await FrpcHttpChecks.RunAsync(factory, principal);
        await ComponentAuthorizationChecks.RunAsync(principal, provider.GetRequiredService<SessionValidityService>(), new Resolver(user.Id));
        await InstallationAuthorizationChecks.RunAsync();
        await DatabaseObservationChecks.RunAsync();
        await DatabaseHttpChecks.RunAsync(factory, principal);
        await DatabaseCredentialAuthorizationChecks.RunAsync();
        await P3IntegrationChecks.RunAsync(factory, principal);
        await P4StatelessChecks.RunAsync();
        await SquidObservationHttpChecks.RunAsync(factory, principal);
        await TailscaleObservationHttpChecks.RunAsync(factory, principal);
        await DockerInventoryHttpChecks.RunAsync(factory, principal,
            revoke: () => { user.SecurityVersion++; users.Update(user); },
            refresh: () =>
            {
                identity.RemoveClaim(identity.FindFirst("security_version")!);
                identity.AddClaim(new("security_version", user.SecurityVersion.ToString()));
            });
        await ComposeUserSourceChecks.RunAsync(factory, principal);
        if (await Read(ObservationPolicy.Docker) is not Ok<int> || reads != 2)
            throw new Exception("Docker observer denied");
        if (await Read(ObservationPolicy.Components) is not Ok<int> ||
            await Read(ObservationPolicy.Components, revoke: true) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Tunnels) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Databases) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Squid) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Tailscale) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Firewall) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Components) is not ForbidHttpResult ||
            await Read(ObservationPolicy.Docker) is not ForbidHttpResult || reads != 4)
            throw new Exception("Revoked observation disclosed or re-read data");
        Console.WriteLine("Observation authorization and revocation checks passed.");
        var archive = await new UnreadableArchive().ReadFactsAsync(default);
        var postgres = await new PostgreSqlComponentAdapter(new UnsupportedDatabase()).ReadFactsAsync(default);
        var now = DateTimeOffset.UnixEpoch;
        if (ObservationSummary.Create(now, archive.Sources).Outcome
                != ObservationOutcome.Unavailable ||
            ObservationSummary.Create(now, postgres.Sources).Outcome
                != ObservationOutcome.Unsupported)
            throw new Exception("Failed and unsupported component probes were conflated");
        var package = new ComponentObservationFacts("fixture", new("fixture", "host", 1,
            RuntimeOwnership.Absent, ComponentSourceMode.SystemPackage,
            new("linux", "x64", null, null, RuntimeInstallMode.SystemPackage, "systemd"), null, false),
            [], []).From("systemPackage").After(archive);
        if (package.State?.Ownership != RuntimeOwnership.Unknown ||
            ObservationSummary.Create(now, package.Sources).Outcome != ObservationOutcome.Partial)
            throw new Exception("A failed archive observation was hidden by an empty package query");
        Console.WriteLine("Component observation projection checks passed.");
        CheckComponentActions(now);
    }

    private static void CheckComponentActions(DateTimeOffset time)
    {
        const ComponentSourceMode mode = ComponentSourceMode.SystemPackage;
        var external = new ComponentObservationFacts("git",
            new("git", Environment.MachineName, 3, RuntimeOwnership.External, mode,
                new("linux", "x64", null, null, RuntimeInstallMode.SystemPackage, "none"), "1.2.3", false),
            [new(mode, "linux", true, null)], [], InstalledPackage: new("git", "1.2.3", "amd64", new string('a', 64)))
            .From("systemPackage");
        var readOnly = external.Project("git", time, false);
        if (readOnly.Actions.Count == 0 || readOnly.Actions.Any(a => a.Decision.Availability != ActionAvailability.Denied))
            throw new Exception("A read-only subject acquired a management action");
        var view = external.Project("git", time, true);
        if (view.CanEnter("install", mode) || !view.CanEnter("register", mode) || !view.CanEnter("uninstall", mode)
            || view.CanEnter("register", ComponentSourceMode.ManagedArchive))
            throw new Exception("External package decisions escaped the observed installation mode");
        var changedVersion = external with { InstalledPackage = external.InstalledPackage! with { Version = "1.2.4" } };
        var drift = changedVersion.Project("git", time, true);
        if (drift.CanEnter("register", mode) || drift.CanEnter("update", mode) || drift.CanEnter("uninstall", mode))
            throw new Exception("A mismatched native version allowed a package action");
        const ComponentSourceMode archiveMode = ComponentSourceMode.ManagedArchive;
        var frpc = new ComponentObservationFacts(ComponentIds.Frpc,
            new(ComponentIds.Frpc, "archive-host", 4, RuntimeOwnership.Managed, archiveMode,
                new("linux", "x64", null, null, RuntimeInstallMode.Archive, "systemd"), "0.61.0", false),
            [new(archiveMode, "linux", true, null)], []).From("runtimeArchive");
        var managed = frpc.Project(ComponentIds.Frpc, time, true);
        if (!managed.CanEnter("rollback", archiveMode) || !managed.CanEnter("uninstall", archiveMode))
            throw new Exception("Verified archive could not enter review");
        foreach (var uncertain in new[]
        {
            frpc with { State = frpc.State! with { Ownership = RuntimeOwnership.Unknown } },
            frpc with { State = frpc.State! with { Ownership = RuntimeOwnership.External } },
            frpc with { Problems = [ComponentProblemCodes.StateUnavailable] },
            frpc with { PendingOperationId = Guid.NewGuid() }
        })
        {
            var review = uncertain.From("runtimeArchive").Project(ComponentIds.Frpc, time, true);
            if (review.CanEnter("rollback", archiveMode) || review.CanEnter("uninstall", archiveMode))
                throw new Exception("Unverified archive ownership allowed removal or rollback");
        }
        var wrongPackage = external with { InstalledPackage = external.InstalledPackage! with { PackageName = "squid" } };
        if (wrongPackage.Project("git", time, true).CanEnter("register", mode))
            throw new Exception("Registration accepted an unrelated installed package");
        var pending = external with { PendingOperationId = Guid.NewGuid() };
        if (pending.Project("git", time, true).CanEnter("recover", mode)
            || pending.Project("git", time, true).CanEnter("update", mode))
            throw new Exception("A running operation was mistaken for a recovery grant");
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "owner")], "test"));
        var interrupted = pending with { State = external.State! with { RecoveryRequired = true } };
        ComponentStateView Inspect(InstallationOperationState state, bool live, string owner = "owner", bool control = false)
        {
            var entry = new InstallationEntry(new(pending.PendingOperationId!.Value, InstallationServiceId.Git,
                InstallationOperationKind.Install, state, InstallationStage.Preflight, null, null, time, null,
                live ? null : time, false), InstallationOperationStore.Reference(owner), "key", "request", [], null);
            return ComponentObservationService.Verify(interrupted, [(entry, live)], actor, control).Project("git", time, true);
        }
        var active = Inspect(InstallationOperationState.Running, true);
        if (active.OperationStatus != ComponentOperationStatus.Active || active.CanEnter("recover", mode)
            || !Inspect(InstallationOperationState.Interrupted, false).CanEnter("recover", mode)
            || Inspect(InstallationOperationState.Failed, true).OperationStatus != ComponentOperationStatus.ReviewRequired
            || Inspect(InstallationOperationState.Running, false).OperationStatus != ComponentOperationStatus.ReviewRequired
            || Inspect(InstallationOperationState.Succeeded, false).OperationStatus != ComponentOperationStatus.ReviewRequired
            || Inspect(InstallationOperationState.Interrupted, false, "other").PendingOperationId != null
            || ComponentObservationService.Verify(interrupted, [], actor, false).OperationStatus != ComponentOperationStatus.ReviewRequired)
            throw new Exception("Component recovery did not respect live execution, ownership or terminal evidence");
        ((ClaimsIdentity)actor.Identity!).AddClaim(new Claim("role", "controller"));
        if (Inspect(InstallationOperationState.Interrupted, false, "other").PendingOperationId != null ||
            Inspect(InstallationOperationState.Interrupted, false, "other", true).PendingOperationId != pending.PendingOperationId ||
            Inspect(InstallationOperationState.Interrupted, false).PendingOperationId != pending.PendingOperationId)
            throw new Exception("Stale controller claim or missing workspace control exposed a foreign receipt");
        ((ClaimsIdentity)actor.Identity!).AddClaim(new Claim("installation:install", "nginx"));
        if (Inspect(InstallationOperationState.Interrupted, false, "other", true).PendingOperationId != null)
            throw new Exception("A different service claim exposed a foreign receipt");
        Console.WriteLine("PASS installation receipt visibility after handoff, own operation and restricted service.");
        var indexFailure = (external with { Problems = [ComponentProblemCodes.PackageIndexUnavailable] })
            .From("systemPackage").Project("git", time, true);
        if (!indexFailure.CanEnter("repair", mode) || active.CanEnter("repair", mode) || readOnly.CanEnter("repair", mode))
            throw new Exception("Package source maintenance ignored permissions or transaction evidence");
        if (!indexFailure.CanEnter("uninstall", mode) || indexFailure.CanEnter("update", mode))
            throw new Exception("Candidate failure must preserve independent removal evidence");
        var wire = System.Text.Json.JsonSerializer.Serialize(view, RelaxKonOsJsonOptions.Default);
        if (System.Text.Json.JsonSerializer.Deserialize<ComponentStateView>(wire, RelaxKonOsJsonOptions.Default)
                ?.CanEnter("update", mode) != true)
            throw new Exception("Component action decision did not round-trip");
        Console.WriteLine("Component permissions, identity, busy and partial-source checks passed.");
    }

    private sealed class UnreadableArchive() : ArchiveComponentAdapter("fixture",
        _ => throw new RuntimeLifecycleException(ComponentProblemCodes.StateUnavailable),
        (_, _, _) => throw new Exception("An observation requested a plan"),
        _ => throw new RuntimeLifecycleException(ComponentProblemCodes.StateUnavailable));

    private sealed class UnsupportedDatabase : IPrivilegedOperationTransport
    {
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken)
        {
            if (request.Operation != PrivilegedOperationKind.PostgreSqlQuery) throw new Exception("Unexpected helper operation");
            var state = new PostgreSqlState(false, false, false, null, 0, null, 0, false, false, null, null, null);
            return Task.FromResult(new PrivilegedOperationResult(true,
                OutputBase64: Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state))));
        }
    }

    internal sealed class Resolver(Guid user) : IUserExecutionContextResolver
    {
        public UserExecutionContext Resolve(ClaimsPrincipal principal) =>
            new(user, new(default, "test", "test", "test"));
    }
}
