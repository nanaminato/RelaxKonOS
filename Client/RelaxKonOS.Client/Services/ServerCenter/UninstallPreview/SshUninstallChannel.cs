using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter;

public sealed partial class SshNetServerCenterTransport
{
    async Task<UninstallEvidence> IUninstallProbeTransport.InspectAsync(PreviewTargetBinding binding, CancellationToken ct)
    {
        if (binding.Entry != PreviewEntry.RemoteSsh || !ServerInstallationId.IsValid(binding.InstallationId)
            || binding.Version is not { Length: > 0 and <= 64 } || _endpoint is not { } endpoint
            || binding.HostRef != ServerHostTargetRules.HostId(endpoint.Host, endpoint.Port, endpoint.UserName)
            || binding.AccountRef != endpoint.UserName) throw new InvalidDataException();
        if (!Enum.IsDefined(binding.Mode)) throw new InvalidDataException();
        var windows = binding.Mode is ServerInstallMode.WindowsSystem or ServerInstallMode.WindowsUser;
        var tools = await new FileServerCenterReleaseSource().ResolveToolsAsync(
            windows ? HostPlatformKind.Windows : HostPlatformKind.Linux, ct);
        using var launcher = tools?.OpenLauncher() ?? throw new InvalidDataException();
        var launcherHash = Convert.ToHexString(await SHA256.HashDataAsync(launcher, ct));
        var input = windows ? WindowsPreviewInput(binding) : JsonSerializer.SerializeToUtf8Bytes(new
        {
            mode = binding.Mode.ToString(), id = binding.InstallationId, version = binding.Version
        });
        var bytes = await Task.Run(async () =>
        {
            // Never pass a target, user name or path as a shell argument.
            using var command = Client.CreateCommand(windows ? WindowsPreviewCommand : LinuxPreviewCommand());
            using var abort = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var execution = command.ExecuteAsync(abort.Token);
            var output = ReadPreviewOutputAsync(command.OutputStream, command.ExtendedOutputStream, abort);
            try
            {
                using (var stdin = command.CreateInputStream())
                    await stdin.WriteAsync(input, abort.Token).ConfigureAwait(false);
                var body = await output.ConfigureAwait(false);
                await execution.ConfigureAwait(false);
                if (command.ExitStatus != 0) throw new InvalidDataException();
                return body;
            }
            finally
            {
                abort.Cancel();
                try { await Task.WhenAll(execution, output).ConfigureAwait(false); }
                catch (Exception) when (execution.IsFaulted || output.IsFaulted || abort.IsCancellationRequested) { }
            }
        }, ct).ConfigureAwait(false);
        return ParsePreview(bytes, binding, launcherHash);
    }

    internal const string WindowsPreviewCommand = "powershell.exe -NoLogo -NoProfile -NonInteractive -Command -";

    internal static byte[] WindowsPreviewInput(PreviewTargetBinding binding)
    {
        static string Read(string name)
        {
            using var stream = typeof(SshNetServerCenterTransport).Assembly.GetManifestResourceStream(
                "RelaxKonOS.Preview." + name) ?? throw new InvalidDataException();
            using var source = new StreamReader(stream, Encoding.UTF8);
            return source.ReadToEnd().Replace("\r\n", "\n");
        }

        // A single compound statement prevents the PowerShell 5.1 stdin host from
        // interpreting an incomplete script. Only the JSON data literal varies.
        var expectations = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new
        {
            mode = binding.Mode.ToString(), id = binding.InstallationId, version = binding.Version, account = binding.AccountRef
        }));
        var script = "& {\n$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" +
            Read("StrictJson.ps1") + "\n" + Read("WindowsUninstallFacts.ps1") + "\n" +
            "try {\n$expected = ConvertFrom-StrictJsonObject ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
            expectations + "')))\n" +
            "$json = ConvertTo-Json -InputObject (Read-WindowsFacts) -Depth 6 -Compress\n" +
            "$bytes = [Text.Encoding]::UTF8.GetBytes($json)\n[Console]::OpenStandardOutput().Write($bytes,0,$bytes.Length)\n" +
            "} catch { exit 1 }\n}\n\n";
        return Encoding.ASCII.GetBytes(script);
    }

    internal static string LinuxPreviewCommand()
    {
        using var stream = typeof(SshNetServerCenterTransport).Assembly.GetManifestResourceStream(
            "RelaxKonOS.Preview.LinuxUninstallFacts.py") ?? throw new InvalidDataException();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return "/usr/bin/python3 -I -B -S -c '" + reader.ReadToEnd().Replace("\r\n", "\n").Replace("'", "'\\''") + "'";
    }

    internal static async Task<byte[]> ReadPreviewOutputAsync(Stream stdout, Stream stderr, CancellationTokenSource abort)
    {
        var remaining = 1024 * 1024;
        // SSH.NET PipeStream reads may block synchronously. Drain both pipes while the channel runs.
        Task<byte[]> Drain(Stream stream, bool keep) => Task.Run(() =>
        {
            try
            {
                var buffer = new byte[8192];
                using var data = new MemoryStream();
                while (true)
                {
                    abort.Token.ThrowIfCancellationRequested();
                    var read = stream.Read(buffer);
                    if (read == 0) return data.ToArray();
                    if (Interlocked.Add(ref remaining, -read) < 0) throw new InvalidDataException();
                    if (keep) data.Write(buffer, 0, read);
                }
            }
            catch { abort.Cancel(); throw; }
        });
        var results = await Task.WhenAll(Drain(stdout, true), Drain(stderr, false)).ConfigureAwait(false);
        return results[0];
    }

    private sealed record PathRow(string Kind, string Path, string Volume);
    private sealed record IntegrationRow(string Kind, bool? Installed, bool? Associated, bool? Running);
    private sealed record ProbeResponse(string Mode, string Id, string Version, PathRow[] Roots, PathRow[] Resources,
        string? Engine, bool? Cleanup, bool? Manifest, bool? Remnants, bool Payload, string Junction, IntegrationRow[] Integrations,
        string[]? Mounted, LinuxDeploymentFacts? Deployment, WindowsConfigurationFacts? WindowsConfiguration,
        string[] Unverified, bool Truncated, bool? GuardianWorkloads, bool? GuardianScriptsBusy, bool? DataBlocked, bool? NestedMihomo, bool? ProxyServerRegistered, bool? OfflineJobBlocked, bool? CleanupPending,
        bool? ProgramShareConflict, bool? DataShareConflict);

    internal static UninstallEvidence ParsePreview(byte[] bytes, PreviewTargetBinding binding, string launcher)
    {
        if (bytes.Length is 0 or > 1048576) throw new InvalidDataException();
        var result = JsonSerializer.Deserialize<ProbeResponse>(bytes, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 6, AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true
        }) ?? throw new InvalidDataException();
        var user = binding.Mode == ServerInstallMode.LinuxUser;
        if ((user || binding.Mode == ServerInstallMode.WindowsUser) && result.ProxyServerRegistered is not null
            || binding.Mode is not (ServerInstallMode.LinuxSystem or ServerInstallMode.WindowsSystem) && result.OfflineJobBlocked is not null
            || binding.Mode == ServerInstallMode.WindowsUser && (result.GuardianWorkloads is not null || result.GuardianScriptsBusy is not null)
            || binding.Mode == ServerInstallMode.LinuxUser && result.NestedMihomo is not null)
            throw new InvalidDataException();
        // Linux can verify absence only. A Windows registry match proves overlap,
        // but no registry match cannot exclude a transient share or alias.
        if (binding.Mode switch
            {
                ServerInstallMode.LinuxSystem => result.ProgramShareConflict != result.DataShareConflict ||
                                                 result.ProgramShareConflict is true,
                ServerInstallMode.WindowsSystem => result.ProgramShareConflict is false || result.DataShareConflict is false,
                _ => result.ProgramShareConflict is not null || result.DataShareConflict is not null
            })
            throw new InvalidDataException();
        if (result.Mode != binding.Mode.ToString() || result.Id != binding.InstallationId || result.Version != binding.Version ||
            !ServerInstallationId.IsValid(result.Id) || result.Resources.Length > 256 ||
            result.Engine is { Length: > 0 } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)))
            throw new InvalidDataException();
        var windows = binding.Mode is ServerInstallMode.WindowsUser or ServerInstallMode.WindowsSystem;
        if (!Enum.TryParse<LinkState>(result.Junction, out var junction) || !Enum.IsDefined(junction) ||
            junction.ToString() != result.Junction || !windows && junction != LinkState.None)
            throw new InvalidDataException();
        PathFact ConvertPath(PathRow row)
        {
            if (row is null || ImpactPaths.CompareNames(row.Path, row.Path, windows) != PathRelation.Same ||
                (windows ? row.Volume != row.Path[..2].ToUpperInvariant() :
                    row.Volume is not { Length: > 0 and <= 32 } || !row.Volume.All(char.IsAsciiDigit)))
                throw new InvalidDataException();
            return new(row.Path, row.Path, row.Volume, PathKind.Verified);
        }
        static T Kind<T>(PathRow row) where T : struct, Enum =>
            row is not null && Enum.TryParse<T>(row.Kind, out var kind) && Enum.IsDefined(kind) && kind.ToString() == row.Kind
                ? kind : throw new InvalidDataException();
        static Finding FindingOf(bool? flag) => flag switch { true => Finding.Present, false => Finding.Absent, _ => Finding.Unknown };
        ResourceKind[] expected = binding.Mode switch
        {
            ServerInstallMode.LinuxUser => [ResourceKind.Server, ResourceKind.Guardian],
            ServerInstallMode.WindowsUser => [ResourceKind.Server, ResourceKind.Startup],
            ServerInstallMode.LinuxSystem => [ResourceKind.Server, ResourceKind.Guardian, ResourceKind.ProxyExpiry, ResourceKind.DockerWatch, ResourceKind.GuardianWatch, ResourceKind.TunnelWatch, ResourceKind.Helper,
                ResourceKind.CertificateRenewal, ResourceKind.PostgreSqlSchedule, ResourceKind.SubscriptionRefresh],
            ServerInstallMode.WindowsSystem => [ResourceKind.Server, ResourceKind.Guardian, ResourceKind.ProxyExpiry, ResourceKind.Helper, ResourceKind.CertificateRenewalService, ResourceKind.SubscriptionRefreshService, ResourceKind.TunnelWatch],
            _ => throw new InvalidDataException()
        };
        if (result.Integrations.Length != expected.Length) throw new InvalidDataException();
        var integrations = new List<IntegrationFact>();
        foreach (var kind in expected)
        {
            var row = result.Integrations.FirstOrDefault(item => item?.Kind == kind.ToString());
            if (row is null || row.Installed != true && (row.Running == true || row.Associated == true) ||
                kind == ResourceKind.Startup && row.Running.HasValue)
                throw new InvalidDataException();
            if (binding.Mode == ServerInstallMode.LinuxSystem && kind is ResourceKind.DockerWatch or ResourceKind.GuardianWatch or ResourceKind.TunnelWatch or ResourceKind.ProxyExpiry
                && (row.Installed, row.Associated, row.Running) is not ((true, true, bool) or (null, null, null)))
                throw new InvalidDataException();
            integrations.Add(new(kind, FindingOf(row.Installed), FindingOf(row.Associated), FindingOf(row.Running)));
        }
        RootRole[] roles = user ? [RootRole.Data, RootRole.State, RootRole.Config, RootRole.Cache] : [RootRole.Data, RootRole.Program];
        if (result.Roots.Length != roles.Length || !roles.ToHashSet().SetEquals(result.Roots.Select(Kind<RootRole>)))
            throw new InvalidDataException();
        RootRole[] scopes = user ? [RootRole.UserServer, RootRole.UserBin, RootRole.UserGuardian, RootRole.UserGuardianProgram, RootRole.State, RootRole.Config, RootRole.Cache] : roles;
        var mounted = new HashSet<RootRole>();
        if (windows != (result.Mounted is null) || windows != (result.WindowsConfiguration is not null) ||
            (binding.Mode == ServerInstallMode.LinuxSystem) != (result.Deployment is not null) ||
            result.Deployment is { Pam: not true, PamManaged: not null }) throw new InvalidDataException();
        foreach (var value in result.Mounted ?? [])
            if (!Enum.TryParse<RootRole>(value, out var role) || role.ToString() != value
                || !scopes.Contains(role) || !mounted.Add(role)) throw new InvalidDataException();
        var roots = result.Roots.Select(row => new RootEvidence(Kind<RootRole>(row), ConvertPath(row))).ToArray();
        var resources = result.Resources.Select(row => new ResourceReference(Kind<ResourceKind>(row), ConvertPath(row))).ToArray();
        static bool PathResource(ResourceKind kind) => kind is ResourceKind.Program or ResourceKind.PlatformDatabase
            or ResourceKind.Credentials or ResourceKind.Deployment or ResourceKind.Certificate or ResourceKind.Audit
            or ResourceKind.Proxy or ResourceKind.Helper or ResourceKind.Cache or ResourceKind.Frp
            or ResourceKind.PostgreSql or ResourceKind.MySql or ResourceKind.DatabaseBackup;
        var unverified = new HashSet<ResourceKind>();
        if (resources.Any(r => !PathResource(r.Resource)) || result.Unverified.Length > 13) throw new InvalidDataException();
        foreach (var value in result.Unverified)
            if (!Enum.TryParse<ResourceKind>(value, out var kind) || kind.ToString() != value
                || !PathResource(kind) || !unverified.Add(kind)) throw new InvalidDataException();
        return new(binding, ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new("ssh", ObservationSourceStatus.Succeeded, [new("ssh", "uninstall.references.partial", true)])]),
            binding.Mode, result.Id, Finding.Present, roots, resources, launcher, result.Engine, EngineSource.Installed,
            FindingOf(result.Engine?.Length > 0 ? true : result.Engine is null ? null : false), FindingOf(result.Payload),
            FindingOf(result.Cleanup), MihomoRemnants: FindingOf(result.Remnants), ManifestInScope: FindingOf(result.Manifest),
            PersonalIdentityMatches: Finding.Present, Junction: junction, Integrations: integrations, MountedScopes: mounted,
            Deployment: result.Deployment, WindowsConfiguration: result.WindowsConfiguration,
            UnverifiedResources: unverified, ReferencesTruncated: result.Truncated,
            CleanupPending: FindingOf(result.CleanupPending), GuardianWorkloads: FindingOf(result.GuardianWorkloads),
            GuardianScriptsBusy: FindingOf(result.GuardianScriptsBusy), DataBlocked: FindingOf(result.DataBlocked),
            NestedMihomo: FindingOf(result.NestedMihomo), ProxyServerRegistered: FindingOf(result.ProxyServerRegistered),
            OfflineJobBlocked: FindingOf(result.OfflineJobBlocked),
            ProgramShareConflict: FindingOf(result.ProgramShareConflict), DataShareConflict: FindingOf(result.DataShareConflict));
    }
}
