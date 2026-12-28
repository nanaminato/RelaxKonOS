using System.Text.Json;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.ManagedRuntimes.PostgreSql;

if (args is ["mysql-product", var mode])
{
    await MySqlProductSmoke.RunAsync(mode);
    return;
}

if (args is ["mysql-remote-plan", var policyPath])
{
    var remote = JsonSerializer.Deserialize<RelaxKonOS.Protocol.Databases.MySqlRemotePolicy>(File.ReadAllBytes(policyPath))!;
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Unit = RelaxKonOS.ManagedRuntimes.MySql.MySqlRemotePlan.Unit(remote),
        Closed = RelaxKonOS.ManagedRuntimes.MySql.MySqlRemotePlan.Firewall(remote, false),
        Open = RelaxKonOS.ManagedRuntimes.MySql.MySqlRemotePlan.Firewall(remote, true),
        Table = RelaxKonOS.ManagedRuntimes.MySql.MySqlRemotePlan.FirewallTable(remote.InstanceId),
        MaterialDirectory = RelaxKonOS.ManagedRuntimes.MySql.MySqlRemotePlan.MaterialDirectory(remote.InstanceId)
    }));
    return;
}
if (args is ["mysql-bootstrap-plan"])
{
    Console.WriteLine(JsonSerializer.Serialize(RelaxKonOS.ManagedRuntimes.MySql.MySqlBootstrapPolicy.Plan(Guid.NewGuid())));
    return;
}
if(args is ["instance-delete-native"]){await PostgreSqlSchedulerSmoke.DeleteInstanceAsync();return;}

if(args is ["scheduler-native"]){await PostgreSqlSchedulerSmoke.RunAsync();return;}

if (args is ["helper-json", _] or ["helper-stdin"])
{
    var request = JsonSerializer.Deserialize<RelaxKonOS.Protocol.Privileged.PrivilegedOperationRequest>((args.Length == 1 ? await Console.In.ReadToEndAsync() : File.ReadAllText(args[1])))!;
    var id = request.OperationId ?? Guid.NewGuid();
    request = request with { OperationId = id, Correlation = RelaxKonOS.Protocol.Observability.CorrelationContext.Create(id, "privileged.operation") };
    var result = await PrivilegedOperationExecutor.ExecuteAsync(request, new([], [], [], []));
    Console.WriteLine(JsonSerializer.Serialize(result));
    return;
}

var instance = Guid.Parse("c4207665-91c4-47e9-8978-6639a70b5de0");
if (args is ["initialization-json"])
{
    Console.WriteLine(JsonSerializer.Serialize(PostgreSqlInitializationPlanner.Create(instance, 55432, 16)));
    return;
}

var checks = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    checks++;
    Console.WriteLine("PASS " + label);
}
foreach (var action in new[] { MySqlAction.Start, MySqlAction.Stop, MySqlAction.Verify, MySqlAction.RecoverAdministrator })
{
    var command = new MySqlRequest(true, action, 3, InstanceId: instance);
    Check(command.Valid && JsonSerializer.Deserialize<MySqlRequest>(JsonSerializer.Serialize(command)) == command
        && !(command with { InstanceId = null }).Valid && !(command with { InstanceId = Guid.Empty }).Valid
        && !(command with { Account = new(instance, "sample") }).Valid,
        $"MySQL {action} binds exactly one reviewed instance");
}
Check(!new MySqlRequest(true, MySqlAction.Install, 1, InstanceId: instance).Valid
    && !new MySqlRequest(true, MySqlAction.Initialize, 1, InstanceId: instance).Valid
    && !new MySqlRequest(true, RecoverOperationId: Guid.NewGuid(), InstanceId: instance).Valid
    && new MySqlRequest(true, MySqlAction.Initialize, 1).Valid
    && new MySqlRequest(true, RecoverOperationId: Guid.NewGuid()).Valid,
    "MySQL provisioning and receipt recovery cannot override the instance");
var mysqlRemote = new RelaxKonOS.Protocol.Databases.MySqlRemotePolicy(instance, "10.77.0.1", "10.77.0.2",
    "tlsfixture", "tlsprobe", RelaxKonOS.Protocol.Databases.MySqlGrant.ReadOnly, "mysql.example.test", Guid.NewGuid(), new string('A', 64));
Check(mysqlRemote.Valid && !(mysqlRemote with { SourceAddress = "10.77.0.0/24" }).Valid
    && !(mysqlRemote with { ListenAddress = "0.0.0.0" }).Valid
    && !(mysqlRemote with { User = "root" }).Valid, "MySQL TLS plans require exact IPv4 identities and reject root");
var mysqlUnit = RelaxKonOS.ManagedRuntimes.MySql.MySqlRemotePlan.Unit(mysqlRemote);
var mysqlBaseline = RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.Baseline;
var mysqlTarget = RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.Target;
var mysqlOldArtifacts = RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.Artifacts(mysqlBaseline);
var mysqlNewArtifacts = RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.Artifacts(mysqlTarget);
Check(mysqlOldArtifacts is { Count: 3 } && mysqlNewArtifacts is { Count: 3 }
    && mysqlOldArtifacts.Select(x => x.Name).SequenceEqual(mysqlNewArtifacts.Select(x => x.Name))
    && mysqlOldArtifacts.All(x => x.FileName.EndsWith("_8.4.11-1ubuntu24.04_amd64.deb", StringComparison.Ordinal))
    && mysqlNewArtifacts.All(x => x.FileName.EndsWith("_8.4.13-1ubuntu24.04_amd64.deb", StringComparison.Ordinal))
    && !mysqlOldArtifacts.Select(x => x.Sha256).Intersect(mysqlNewArtifacts.Select(x => x.Sha256)).Any(),
    "MySQL maintenance freezes distinct Oracle core artifact sets");
Check(RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.CanUpdate(mysqlBaseline, mysqlTarget)
    && !RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.CanUpdate(mysqlTarget, mysqlBaseline)
    && !RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.CanUpdate(mysqlTarget, mysqlTarget)
    && RelaxKonOS.ManagedRuntimes.MySql.MySqlMaintenancePolicy.Artifacts("8.4.12") is null,
    "MySQL maintenance allows only the qualified native patch transition");
Check(mysqlUnit.Contains("--bind-address=10.77.0.1") && mysqlUnit.Contains("--require-secure-transport=ON")
    && mysqlUnit.Contains("--mysqlx=OFF") && !mysqlUnit.Contains("--skip-networking"),
    "MySQL TLS plan binds only the selected address and retains the X Plugin restriction");
var closedFirewall = RelaxKonOS.ManagedRuntimes.MySql.MySqlRemotePlan.Firewall(mysqlRemote, false);
Check(!closedFirewall.Contains("ip saddr") && closedFirewall.Contains("tcp dport 3306 counter drop"),
    "MySQL closed guard does not admit any source");
var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
var noble = PostgreSqlPlatform.Noble;
var policy = File.ReadAllText(Path.Combine(fixtures, "noble-policy.txt"));
var artifacts = File.ReadAllText(Path.Combine(fixtures, "noble-install-uris.txt"));
Check(PostgreSqlBootstrapPolicy.TryResolve(noble, policy, artifacts, out var target, out var problem)
    && target is not null && problem is null, "actual Noble APT snapshot resolves");
Check(target!.Version == "16.15-0ubuntu0.24.04.1"
    && target.Sha256 == "d60ae76fb862cd4cca7bfdcdcdcc271c5e1d75f6b7915305ce2d962735a4b666"
    && target.Dependencies.Count == 36, "exact server artifact and full dependency closure retained");
Check(target.Dependencies.Any(x => x.FileName.StartsWith("libc6_", StringComparison.Ordinal)), "system package upgrades remain visible");
Check(!PostgreSqlBootstrapPolicy.TryResolve(noble, policy.Replace("Installed: (none)", "Installed: 16.2-1ubuntu4"), artifacts, out _, out problem)
    && problem == "database.external_installation", "external install is never adopted by a fresh plan");
foreach (var version in new[] { "16.2-1ubuntu4", "16.14-0ubuntu0.24.04.1", "17.1-0ubuntu0.24.04.1", "16.15-1.pgdg24.04+1", "16.15-0ubuntu0.26.04.1", "16.15rc1", "16.15-0ubuntu0.24.04.1\n" })
    Check(!noble.SupportsPackageVersion(version), "reject unsupported version " + version.Trim());
Check(noble.SupportsPackageVersion("16.16-0ubuntu0.24.04.1"), "new stable Noble patch can be evaluated without a hardcoded release list");
Check(PostgreSqlBootstrapPolicy.CheckTarget(noble, target with { Suite = "resolute-updates" }) == "database.source_unsupported", "cross-release repository refused");
Check(PostgreSqlBootstrapPolicy.CheckTarget(noble, target with { Architecture = "arm64" }) == "database.platform_unsupported", "unverified architecture refused");
Check(PostgreSqlBootstrapPolicy.CheckTarget(noble, target with { Sha256 = "" }) == "database.package_unresolved", "missing SHA256 refused");
foreach (var uri in new[] { "https://archive.ubuntu.com.evil.example/ubuntu/pool/x.deb", "http://archive.ubuntu.com:8080/ubuntu/pool/x.deb", "http://archive.ubuntu.com/ubuntu/pool/x.deb?token=x" })
    Check(PostgreSqlBootstrapPolicy.CheckTarget(noble, target with { Dependencies = target.Dependencies.Select((x, i) => i == 0 ? x with { Uri = uri } : x).ToArray() })
        is not null, "dependency origin cannot widen source policy");
Check(PostgreSqlBootstrapPolicy.CheckTarget(noble, target with { Dependencies = target.Dependencies.Where(x => !x.FileName.StartsWith("postgresql-common_", StringComparison.Ordinal)).ToArray() })
    == "database.package_dependencies_incomplete", "service-owner package required separately from server binary");
Check(!AptPackageResolution.MatchesModuleResolution(target, target with { Dependencies = target.Dependencies.Skip(1).ToArray() }), "frozen dependency removal is drift");
Check(!PostgreSqlBootstrapPolicy.TryResolve(noble, policy.Replace("  Installed: (none)", ""), artifacts, out _, out problem)
    && problem == "database.inventory_unknown", "missing installed state cannot imply absence");
Check(!PostgreSqlBootstrapPolicy.TryResolve(noble, policy.Replace("Installed: (none)", "Installed: unknown"), artifacts, out _, out problem)
    && problem == "database.inventory_unknown", "unknown installed state cannot imply absence");
Check(PostgreSqlBootstrapPolicy.CheckTarget(noble, target with { RepositoryId = "forged|noble|main|amd64" }) == "database.source_unsupported", "repository identity matches its fields");
var common = target.Dependencies.Single(x => x.FileName.StartsWith("postgresql-common_", StringComparison.Ordinal));
Check(PostgreSqlBootstrapPolicy.CheckTarget(noble, target with { Dependencies = [.. target.Dependencies, common with { FileName = "postgresql-common_257build1.2_all.deb" }] })
    == "database.package_dependencies_unsupported", "two revisions of the same dependency cannot be frozen");
var host = new PostgreSqlHostObservation("linux", "ubuntu", "24.04", "amd64", true, true, [], [], true, true);
Check(PostgreSqlBootstrapPolicy.CheckHost(host) is null, "clean target passes preflight, without granting execution");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { Version = "26.04" }) is null, "Resolute host passes matching preflight");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { Distribution = "debian", Version = "13" }) is null, "Trixie host passes matching preflight");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { Distribution = "debian", Version = "12" }) == "database.platform_unsupported", "unverified Debian release refused");
var trixie = PostgreSqlPlatform.Trixie;
var resolute = PostgreSqlPlatform.Resolute;
Check(PostgreSqlPlatform.FromOsRelease(["ID=debian", "VERSION_ID=\"13\""]) == trixie
    && PostgreSqlPlatform.FromOsRelease(["ID=ubuntu", "VERSION_ID=26.04"]) == resolute
    && PostgreSqlPlatform.FromOsRelease(["ID=debian", "ID=ubuntu", "VERSION_ID=13"]) is null,
    "os-release chooses an unambiguous native package profile");
var trixieSources = trixie.GetAptSources("""
    500 http://deb.debian.org/debian stable/main amd64 Packages
        release o=Debian,a=stable,n=trixie,l=Debian,c=main,b=amd64
    500 http://deb.debian.org/debian-security stable-security/main amd64 Packages
        release o=Debian,a=stable-security,n=trixie-security,l=Debian-Security,c=main,b=amd64
    500 http://deb.debian.org/debian stable-updates/main amd64 Packages
        release o=Debian,a=stable-updates,n=forky-updates,l=Debian,c=main,b=amd64
    500 http://deb.debian.org/debian trixie-backports/main amd64 Packages
    500 http://security.debian.org/debian-security trixie/main amd64 Packages
    """);
Check(trixieSources.Count == 2
    && trixieSources.Any(source => source.Contains("trixie-stable.gpg]") && source.EndsWith("/debian trixie main"))
    && trixieSources.Any(source => source.Contains("security-automatic.gpg]") && source.EndsWith("/debian-security trixie-security main")),
    "Debian aliases resolve to the observed codename with separate archive and security keys");
Check(trixie.SupportsPackageVersion("17.12-0+deb13u1") && !trixie.SupportsPackageVersion("17.10-0+deb13u2")
    && !trixie.SupportsPackageVersion("17.12-1.pgdg13+1"), "Trixie admits only supported distribution patch versions");
Check(resolute.SupportsPackageVersion("18.7-0ubuntu0.26.04.1") && !resolute.SupportsPackageVersion("18.3-1")
    && !resolute.SupportsPackageVersion("18.7-1.pgdg24.04+2"), "Resolute admits only supported distribution patch versions");
Check(resolute.GetAptSources("500 http://archive.ubuntu.com/ubuntu noble-updates/main amd64 Packages").Count == 0,
    "Ubuntu profiles do not reuse another release's signed sources");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { SystemdAvailable = false }) == "database.service_host_unavailable", "package-test container cannot claim systemd readiness");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { ExistingPackages = null }) == "database.inventory_unknown", "unknown inventory is not absent");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { ExistingPackages = ["postgresql-common"] }) == "database.external_installation", "shared package collision blocks bootstrap");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { PathsAbsent = false }) == "database.external_installation", "nonempty or foreign paths block bootstrap");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { PortAvailable = false }) == "database.port_conflict", "port collision blocks bootstrap");
Check(PostgreSqlBootstrapPolicy.CheckHost(host with { PackageAuditClean = false }) == "database.package_recovery_required", "pending package state blocks bootstrap");
var init = PostgreSqlInitializationPlanner.Create(instance, 55432, 16);
Check(init.CreateArguments.Contains("--auth-local=peer") && init.CreateArguments.Contains("--auth-host=scram-sha-256")
    && !init.CreateArguments.Contains("--start"), "both authentication classes explicit and no start before validation");
Check(!init.HbaConfiguration.Contains("trust", StringComparison.Ordinal) && init.HbaConfiguration.Contains("::/0 reject", StringComparison.Ordinal), "HBA denies other sources in both families");
Check(init.ServiceName == "postgresql@16-rkc420766591c447e989786639a70b5de0.service"
    && init.SocketDirectory != "/tmp" && init.DataDirectory.Contains(instance.ToString("N")), "stable instance-bound paths and concrete service identity");
var nextMajor = PostgreSqlInitializationPlanner.Create(instance, 55432, 18);
Check(nextMajor.ServiceName.StartsWith("postgresql@18-", StringComparison.Ordinal) && nextMajor.ConfigurationDirectory.StartsWith("/etc/postgresql/18/", StringComparison.Ordinal)
    && nextMajor.DataDirectory == init.DataDirectory && nextMajor.CreateArguments.Contains("18"), "new major preserves instance data identity but changes service and configuration identity");
var trixieInstance = PostgreSqlInitializationPlanner.Create(instance, 55432, 17);
Check(trixieInstance.ServiceName.StartsWith("postgresql@17-", StringComparison.Ordinal)
    && trixieInstance.ConfigurationDirectory.StartsWith("/etc/postgresql/17/", StringComparison.Ordinal),
    "Debian PostgreSQL gets its own native cluster and unit names");
try { PostgreSqlInitializationPlanner.Create(instance, 55432, 19); throw new Exception("accepted unsupported major"); }
catch (ArgumentOutOfRangeException) { checks++; }
var secondInstance = Guid.Parse("11abdb5e-2aff-4d11-8fc8-2cf21c441233");
var second = PostgreSqlInitializationPlanner.Create(secondInstance, 55433, 16);
Check(second.DataDirectory != init.DataDirectory && second.ConfigurationDirectory != init.ConfigurationDirectory
    && second.SocketDirectory != init.SocketDirectory && second.ServiceName != init.ServiceName,
    "same-major clusters use distinct data, configuration, socket and service identities");
Check(PostgreSqlInitializationPlanner.BackupRoot(instance) != PostgreSqlInitializationPlanner.BackupRoot(secondInstance),
    "backup roots differ even when backup IDs match");
const string stoppedCluster = "16 external 55432 down postgres /var/lib/postgresql/16/external /var/log/postgresql/pg.log";
Check(PostgreSqlInitializationPlanner.CheckClusterPort(stoppedCluster, 55432) == "database.port_conflict",
    "stopped cluster retains its configured port reservation");
Check(PostgreSqlInitializationPlanner.CheckClusterPort(stoppedCluster, 55433) is null,
    "distinct configured ports remain eligible for the native bind probe");
Check(PostgreSqlInitializationPlanner.CheckClusterPort("16 external unknown down", 55433) == "database.inventory_unknown",
    "unparseable cluster inventory blocks port assignment");
foreach (var port in new[] { -1, 0, 1023, 65536 })
{
    try { PostgreSqlInitializationPlanner.Create(instance, port, 16); throw new Exception("accepted invalid port"); }
    catch (ArgumentOutOfRangeException) { checks++; }
}
try { PostgreSqlInitializationPlanner.Create(Guid.Empty, 5432, 16); throw new Exception("accepted empty instance"); }
catch (ArgumentException) { checks++; }
Console.WriteLine($"PostgreSQL checks passed: {checks}");
