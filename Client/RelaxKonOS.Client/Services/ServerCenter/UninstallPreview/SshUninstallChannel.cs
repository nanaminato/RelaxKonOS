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
        if (binding.Mode is not (ServerInstallMode.LinuxSystem or ServerInstallMode.LinuxUser))
            return new(binding, ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("ssh", ObservationSourceStatus.Unsupported, [new("ssh", "uninstall.unsupported", false)])]),
                null, null, Finding.Unknown, [], []);
        var tools = await new FileServerCenterReleaseSource().ResolveToolsAsync(HostPlatformKind.Linux, ct);
        using var launcher = tools?.OpenLauncher() ?? throw new InvalidDataException();
        var launcherHash = Convert.ToHexString(await SHA256.HashDataAsync(launcher, ct));
        var input = JsonSerializer.SerializeToUtf8Bytes(new
        {
            mode = binding.Mode.ToString(), id = binding.InstallationId, version = binding.Version
        });
        var bytes = await Task.Run(async () =>
        {
            // The shell sees a constant program only. Identity expectations go to stdin as JSON.
            using var command = Client.CreateCommand(LinuxPreviewCommand());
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
    private sealed record ProbeResponse(string Mode, string Id, string Version, PathRow[] Roots, PathRow[] Resources,
        string? Engine, bool? Cleanup, bool? Manifest, bool? Remnants);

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
        if (result.Mode != binding.Mode.ToString() || result.Id != binding.InstallationId || result.Version != binding.Version ||
            !ServerInstallationId.IsValid(result.Id) || result.Resources.Length > 256 ||
            result.Engine is { Length: > 0 } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)))
            throw new InvalidDataException();
        static PathFact ConvertPath(PathRow row)
        {
            if (row is null || row.Volume is not { Length: > 0 and <= 32 } || !row.Volume.All(char.IsAsciiDigit)
                || ImpactPaths.CompareNames(row.Path, row.Path, false) != PathRelation.Same)
                throw new InvalidDataException();
            return new(row.Path, row.Path, row.Volume, PathKind.Verified);
        }
        static T Kind<T>(PathRow row) where T : struct, Enum =>
            row is not null && Enum.TryParse<T>(row.Kind, out var kind) && Enum.IsDefined(kind) && kind.ToString() == row.Kind
                ? kind : throw new InvalidDataException();
        static Finding FindingOf(bool? flag) => flag switch { true => Finding.Present, false => Finding.Absent, _ => Finding.Unknown };
        RootRole[] roles = user ? [RootRole.Data, RootRole.State, RootRole.Config, RootRole.Cache] : [RootRole.Data, RootRole.Program];
        if (result.Roots.Length != roles.Length || !roles.ToHashSet().SetEquals(result.Roots.Select(Kind<RootRole>)))
            throw new InvalidDataException();
        var roots = result.Roots.Select(row => new RootEvidence(Kind<RootRole>(row), ConvertPath(row))).ToArray();
        var resources = result.Resources.Select(row => new ResourceReference(Kind<ResourceKind>(row), ConvertPath(row))).ToArray();
        return new(binding, ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new("ssh", ObservationSourceStatus.Succeeded, [new("ssh", "uninstall.references.partial", true)])]),
            binding.Mode, result.Id, Finding.Present, roots, resources, launcher, result.Engine, EngineSource.Installed,
            FindingOf(result.Engine?.Length > 0 ? true : result.Engine is null ? null : false), Finding.Present,
            FindingOf(result.Cleanup), MihomoRemnants: FindingOf(result.Remnants), ManifestInScope: FindingOf(result.Manifest),
            PersonalIdentityMatches: Finding.Present);
    }
}
