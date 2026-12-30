using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>Elevated runtime owner shared by the Windows service and console host. Never invokes UAC.</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsManagedRuntimeHost
{
    private const long MaximumArchiveBytes = 128L * 1024 * 1024;
    private const string IntegrityFile = ".helper-integrity.json";
    internal const string ManagedMarker = "RelaxKonOS owns this Nginx installation. Do not move this marker.\n";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<PrivilegedOperationResult> ExecuteAsync(ManagedRuntimeRequest? request, WindowsManagedRuntimePolicy? policy)
    {
        if (request is null || policy is null || !WindowsRuntimeConfigurationWriter.IsValidRequest(request)) return Failure(PrivilegedProblemCode.InvalidRequest);
        await Gate.WaitAsync();
        try
        {
            policy.Validate();
            WindowsManagedRuntimePolicy.RequireNoLinks(policy.NginxRoot);
            WindowsManagedRuntimePolicy.RequireNoLinks(policy.PrivateRoot);
            if (request.Runtime == ManagedRuntime.Nginx) return await NginxAsync(request, policy);
            return await FrpAsync(request, policy);
        }
        catch (UnauthorizedAccessException) { return Failure(PrivilegedProblemCode.ResourceNotAllowed); }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or FormatException or ArgumentException)
        { return Failure(PrivilegedProblemCode.InvalidRequest); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        { return Failure(PrivilegedProblemCode.HelperUnavailable); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        { return Failure(PrivilegedProblemCode.InternalError); }
        finally { Gate.Release(); }
    }

    public static async Task<PrivilegedOperationResult> FileAsync(PrivilegedOperationRequest request, WindowsManagedRuntimePolicy? policy)
    {
        if (policy is null) return Failure(PrivilegedProblemCode.ResourceNotAllowed);
        var clean = new PrivilegedOperationRequest(request.Operation, Path: request.Path,
            DestinationPath: request.DestinationPath, Overwrite: request.Overwrite, ContentBase64: request.ContentBase64,
            OperationId: request.OperationId, Correlation: request.Correlation, Version: request.Version);
        if (request != clean) return Failure(PrivilegedProblemCode.InvalidRequest);
        await Gate.WaitAsync();
        try
        {
            policy.Validate();
            RequireProtectedPath(policy.NginxRoot, directory: true);
            var path = AllowedNginxFile(request.Path, policy);
            switch (request.Operation)
            {
                case PrivilegedOperationKind.NginxWriteManagedFile:
                    var bytes = Convert.FromBase64String(request.ContentBase64 ?? "");
                    if (bytes.Length > PrivilegedOperationProtocol.MaximumFileContentBytes) return Failure(PrivilegedProblemCode.ContentTooLarge);
                    if (path.Contains(".conf", StringComparison.OrdinalIgnoreCase)) ValidateNginxText(Encoding.UTF8.GetString(bytes), policy);
                    ProtectDirectory(Path.GetDirectoryName(path)!, policy);
                    await AtomicWriteAsync(path, bytes, NginxFileSecurity(policy, policy.NginxRoot, path));
                    break;
                case PrivilegedOperationKind.NginxMoveManagedFile:
                    File.Move(path, AllowedNginxFile(request.DestinationPath, policy), request.Overwrite);
                    break;
                case PrivilegedOperationKind.NginxDeleteManagedFile:
                    File.Delete(path);
                    break;
                default: return Failure(PrivilegedProblemCode.InvalidRequest);
            }
            return new PrivilegedOperationResult(true);
        }
        catch (UnauthorizedAccessException) { return Failure(PrivilegedProblemCode.ResourceNotAllowed); }
        catch (Exception error) when (error is IOException or ArgumentException or FormatException)
        { return Failure(PrivilegedProblemCode.InvalidRequest); }
        finally { Gate.Release(); }
    }

    private static string AllowedNginxFile(string? path, WindowsManagedRuntimePolicy policy)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new UnauthorizedAccessException();
        var canonical = Path.GetFullPath(path);
        // Config and site metadata only; binary, DLL, integrity and package changes have dedicated verbs.
        if (!WindowsManagedRuntimePolicy.Contains(Path.Combine(policy.NginxRoot, "conf"), canonical)
            || canonical == Path.Combine(policy.NginxRoot, "conf")
            || Regex.IsMatch(Path.GetFileName(canonical), "\\.(exe|dll|ps1|bat|cmd)$", RegexOptions.IgnoreCase)
            || Path.GetFileName(canonical).StartsWith(".helper-", StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException();
        if (Path.GetFileName(canonical).Equals("mime.types", StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException();
        WindowsManagedRuntimePolicy.RequireNoLinks(canonical);
        return canonical;
    }

    private static async Task<PrivilegedOperationResult> NginxAsync(ManagedRuntimeRequest request, WindowsManagedRuntimePolicy policy,
        RelaxKonOS.Protocol.ManagedRuntimes.ComponentPinnedArchive? pin = null, Guid? operationId = null, RelaxKonOS.Protocol.ManagedRuntimes.RuntimeDownloadProxy? proxy = null)
    {
        if (request.ProfileId is not null || request.Client is not null || request.Server is not null) return Failure(PrivilegedProblemCode.InvalidRequest);
        var root = policy.NginxRoot;
        if (request.Action == ManagedRuntimeAction.Install)
        {
            if (request.Version is not { Length: <= 32 } || !Regex.IsMatch(request.Version, "^[0-9]+\\.[0-9]+\\.[0-9]+$")) return Failure(PrivilegedProblemCode.InvalidRequest);
            if (Directory.Exists(root) || File.Exists(root)) return Failure(PrivilegedProblemCode.Conflict);
            var parent = Path.GetDirectoryName(root)!;
            ProtectDirectory(parent, policy);
            var staging = Path.Combine(parent, ".nginx-" + Guid.NewGuid().ToString("N"));
            ProtectDirectory(staging, policy);
            try
            {
                var archive = Path.Combine(staging, "official.zip");
                if (request.ArchivePath is { } localArchive)
                {
                    await using var input = File.OpenRead(AllowedArchive(localArchive, policy));
                    await using var output = CreateProtectedFile(archive);
                    await CopyBoundedAsync(input, output);
                }
                else if (pin is null) await DownloadAsync($"https://nginx.org/download/nginx-{request.Version}.zip", archive);
                else
                {
                    await using var output = CreateProtectedFile(archive);
                    await new RelaxKonOS.ManagedRuntimes.RuntimePinnedArchiveTransfer().CopyAsync(pin, output, proxy, CancellationToken.None);
                }
                if (pin is not null && (!Convert.ToHexString(await HashAsync(archive)).Equals(pin.Sha256, StringComparison.OrdinalIgnoreCase)
                    || new FileInfo(archive).Length > pin.MaximumBytes)) return Failure(PrivilegedProblemCode.AccessDenied);
                if (request.ArchivePath is not null && pin is not null)
                {
                    var supplied = AllowedArchive(request.ArchivePath, policy);
                    var suppliedHash = await HashAsync(supplied);
                    var officialHash = await HashAsync(archive);
                    if (!CryptographicOperations.FixedTimeEquals(suppliedHash, officialHash)) return Failure(PrivilegedProblemCode.AccessDenied);
                }
                var extracted = Path.Combine(staging, "package");
                ExtractNginx(archive, extracted, request.Version!, policy);
                var package = Path.Combine(extracted, "nginx-" + request.Version);
                var conf = Path.Combine(package, "conf");
                var entry = Path.Combine(conf, "nginx.conf");
                var includes = Path.Combine(conf, "conf.d");
                if (Directory.Exists(includes) || File.Exists(includes) || new FileInfo(entry).Length > 1024 * 1024)
                    return Failure(PrivilegedProblemCode.InvalidRequest);
                var utf8 = new UTF8Encoding(false, true);
                var initial = WindowsRuntimeConfigurationWriter.PrepareNginxSiteIncludes(
                    utf8.GetString(await File.ReadAllBytesAsync(entry)), package);
                ProtectDirectory(Path.Combine(includes, "relaxkonos.d"), policy);
                await File.WriteAllTextAsync(entry, initial, utf8);
                ProtectOwnedTree(package, policy);
                await SaveIntegrityAsync(package, ["nginx.exe"]);
                await File.WriteAllTextAsync(Path.Combine(package, ".relaxkonos-managed"), ManagedMarker);
                if (pin is not null)
                {
                    if (operationId is null || !await VerifyPinnedNginxAsync(package, pin)) return Failure(PrivilegedProblemCode.InvalidRequest);
                    var receipt = Path.Combine(package, ".helper-component-install.json");
                    using var stream = CreateProtectedFile(receipt);
                    JsonSerializer.Serialize(stream, new NginxArchiveReceipt(operationId.Value, pin));
                    stream.Flush(true);
                }
                Directory.Move(package, root);
                return new PrivilegedOperationResult(true);
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        }
        if (request.Version is not null || request.ArchivePath is not null) return Failure(PrivilegedProblemCode.InvalidRequest);
        if (request.Action == ManagedRuntimeAction.Status)
            return WindowsComponentService.NginxStatus(root) is { } running
                ? new PrivilegedOperationResult(true, NginxRunning: running)
                : Failure(PrivilegedProblemCode.RecoveryRequired);
        if (!await VerifyIntegrityAsync(root, "nginx.exe")) return Failure(PrivilegedProblemCode.ResourceNotAllowed);
        if (request.Action == ManagedRuntimeAction.Uninstall)
        {
            await WindowsComponentService.RemoveAsync(ComponentKind.Nginx, root);
            for (var i = 0; i < 40 && NginxRunning(root); i++) await Task.Delay(100);
            if (NginxRunning(root)) return Failure(PrivilegedProblemCode.Conflict);
            RequireTreeWithoutLinks(root);
            // A binary receipt is not proof of ownership of sites, keys, logs
            // or changes to the distribution's sample files. Keep their ACLs
            // and make room for a new installation without copying the tree.
            var id = Guid.NewGuid();
            var retained = Path.Combine(Path.GetDirectoryName(root)!, NginxRetainedTree.Prefix + id.ToString("N"));
            var before = InspectForRetention(root);
            if (!await VerifyIntegrityAsync(root, "nginx.exe")) return Failure(PrivilegedProblemCode.ResourceNotAllowed);
            File.Delete(Path.Combine(root, "nginx.exe"));
            Directory.Move(root, retained);
            RecordRetention(retained, id, before, policy);
            return new PrivilegedOperationResult(true);
        }
        foreach (var config in Directory.EnumerateFiles(Path.Combine(root, "conf"), "*.conf", SearchOption.AllDirectories))
        {
            WindowsManagedRuntimePolicy.RequireNoLinks(config);
            ValidateNginxText(await File.ReadAllTextAsync(config), policy);
        }
        return request.Action switch
        {
            ManagedRuntimeAction.Test => await NginxCommandAsync(root, ["-t"]),
            ManagedRuntimeAction.Stop => await StopNginxAsync(root),
            ManagedRuntimeAction.Reload => await ReloadNginxAsync(root),
            ManagedRuntimeAction.Start => await StartNginxAsync(root),
            ManagedRuntimeAction.Restart => await RestartNginxAsync(root),
            _ => Failure(PrivilegedProblemCode.InvalidRequest),
        };
    }

    private static async Task<PrivilegedOperationResult> FrpAsync(ManagedRuntimeRequest request, WindowsManagedRuntimePolicy policy)
    {
        switch (request.Runtime)
        {
            case ManagedRuntime.Frpc when request.Action is not (ManagedRuntimeAction.Install or ManagedRuntimeAction.Uninstall)
                                          && (request.ProfileId is null || request.ProfileId == Guid.Empty):
                return Failure(PrivilegedProblemCode.InvalidRequest);
            case ManagedRuntime.Frps when request.ProfileId is not null:
                return Failure(PrivilegedProblemCode.InvalidRequest);
        }

        var key = request.Runtime == ManagedRuntime.Frps ? "frps" : request.ProfileId?.ToString("N") ?? "frpc";
        var releases = Path.Combine(policy.PrivateRoot, "frp", "versions");
        if (request.Action == ManagedRuntimeAction.Install)
        {
            if (request.Runtime != ManagedRuntime.Frpc || request.Client is not null || request.Server is not null || request.ProfileId is not null) return Failure(PrivilegedProblemCode.InvalidRequest);
            var official = RelaxKonOS.ManagedRuntimes.ComponentPackages.OfficialComponentReleases.Describe("frpc", WindowsManagedRuntimePolicy.Rid, request.Version ?? "");
            var pin = new WindowsFrpRelease(official.Version, official.Rid, official.DownloadUrl, official.Sha256 ?? "", official.Format);
            ProtectDirectory(policy.PrivateRoot, policy);
            ProtectDirectory(releases, policy);
            var destination = Path.Combine(releases, pin.Version);
            if (Directory.Exists(destination)) return await VerifyFrpArchiveIdentityAsync(destination, pin)
                && await VerifyIntegrityAsync(destination, "frpc.exe") && await VerifyIntegrityAsync(destination, "frps.exe")
                ? new PrivilegedOperationResult(true) : Failure(PrivilegedProblemCode.ResourceNotAllowed);
            if (request.ArchivePath is null)
            {
                official = await new RelaxKonOS.ManagedRuntimes.ComponentPackages.OfficialComponentReleases().ResolveAsync("frpc", WindowsManagedRuntimePolicy.Rid, official.Version, CancellationToken.None);
                pin = pin with { Sha256 = official.Sha256 ?? "" };
            }
            var stage = Path.Combine(releases, ".install-" + Guid.NewGuid().ToString("N"));
            ProtectDirectory(stage, policy);
            try
            {
                var archive = Path.Combine(stage, "release.zip");
                if (request.ArchivePath is { } supplied)
                {
                    await using var input = File.OpenRead(AllowedArchive(supplied, policy));
                    await using var output = CreateProtectedFile(archive);
                    await CopyBoundedAsync(input, output);
                }
                else await DownloadAsync(pin.Url, archive);
                var archiveHash = await HashAsync(archive);
                if (pin.Sha256.Length > 0 && !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(pin.Sha256), archiveHash)) return Failure(PrivilegedProblemCode.AccessDenied);
                pin = pin with { Sha256 = Convert.ToHexString(archiveHash) };
                var extracted = Path.Combine(stage, "package");
                ProtectDirectory(extracted, policy);
                ExtractFrp(archive, extracted, policy);
                ProtectOwnedTree(extracted, policy);
                if (!await VerifyNativeFrpVersionAsync(extracted, "frpc.exe", pin.Version)
                    || !await VerifyNativeFrpVersionAsync(extracted, "frps.exe", pin.Version)) return Failure(PrivilegedProblemCode.InvalidRequest);
                await SaveIntegrityAsync(extracted, ["frpc.exe", "frps.exe"]);
                await AtomicWriteAsync(Path.Combine(extracted, ".helper-archive.json"), JsonSerializer.SerializeToUtf8Bytes(pin));
                Directory.Move(extracted, destination);
                return new PrivilegedOperationResult(true);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
        }
        if (request.ArchivePath is not null) return Failure(PrivilegedProblemCode.InvalidRequest);
        switch (request.Action)
        {
            case ManagedRuntimeAction.Uninstall:
            {
                if (request.Runtime != ManagedRuntime.Frpc || request.ProfileId is not null || request.Client is not null || request.Server is not null) return Failure(PrivilegedProblemCode.InvalidRequest);
                await WindowsComponentService.RemoveFrpAsync(policy.PrivateRoot);
                if (Directory.Exists(releases)) { RequireTreeWithoutLinks(releases); Directory.Delete(releases, recursive: true); }
                return new PrivilegedOperationResult(true);
            }
            case ManagedRuntimeAction.Status:
                return new PrivilegedOperationResult(true, ComponentProcess: WindowsComponentService.Snapshot(request.Runtime == ManagedRuntime.Frpc ? ComponentKind.Frpc : ComponentKind.Frps, policy.PrivateRoot, request.ProfileId?.ToString("N")));
            case ManagedRuntimeAction.Stop:
                await WindowsComponentService.StopAsync(request.Runtime == ManagedRuntime.Frpc ? ComponentKind.Frpc : ComponentKind.Frps, policy.PrivateRoot, request.ProfileId?.ToString("N"));
                return new PrivilegedOperationResult(true, ComponentProcess: WindowsComponentService.Snapshot(request.Runtime == ManagedRuntime.Frpc ? ComponentKind.Frpc : ComponentKind.Frps, policy.PrivateRoot, request.ProfileId?.ToString("N")));
        }

        if (request.Action is not (ManagedRuntimeAction.Start or ManagedRuntimeAction.Test)) return Failure(PrivilegedProblemCode.InvalidRequest);
        var expectedRelease = RelaxKonOS.ManagedRuntimes.ComponentPackages.OfficialComponentReleases.Describe("frpc", WindowsManagedRuntimePolicy.Rid, request.Version ?? "");
        var release = Path.Combine(releases, request.Version!);
        var binary = request.Runtime == ManagedRuntime.Frpc ? "frpc.exe" : "frps.exe";
        if (!await VerifyFrpArchiveIdentityAsync(release, new WindowsFrpRelease(expectedRelease.Version, expectedRelease.Rid, expectedRelease.DownloadUrl, "", expectedRelease.Format)))
            return Failure(PrivilegedProblemCode.ResourceNotAllowed);
        if (!await VerifyIntegrityAsync(release, binary)) return Failure(PrivilegedProblemCode.ResourceNotAllowed);
        var config = request.Runtime == ManagedRuntime.Frpc
            ? WindowsRuntimeConfigurationWriter.Client(request.Client, request.Server)
            : WindowsRuntimeConfigurationWriter.Server(request.Server, request.Client);
        var configRoot = Path.Combine(policy.PrivateRoot, "frp", "config", key);
        ProtectDirectory(Path.GetDirectoryName(configRoot)!, policy, privateConfiguration: true);
        ProtectDirectory(configRoot, policy, privateConfiguration: true);
        var candidate = Path.Combine(configRoot, ".candidate.toml");
        await AtomicWriteAsync(candidate, Encoding.UTF8.GetBytes(config));
        var executable = Path.Combine(release, binary);
        var verified = await RunAsync(executable, release, ["verify", "-c", candidate]);
        if (!verified.Success || request.Action == ManagedRuntimeAction.Test) { File.Delete(candidate); return verified; }
        // Verify before stopping the last valid instance; retain its configuration for rollback.
        var active = Path.Combine(configRoot, "active.toml");
        var kind = request.Runtime == ManagedRuntime.Frpc ? ComponentKind.Frpc : ComponentKind.Frps;
        await WindowsComponentService.ApplyFrpAsync(kind, policy.PrivateRoot, executable, candidate, active,
            request.ProfileId?.ToString("N"), request.AppliedIdentity!);
        return new PrivilegedOperationResult(true, ComponentProcess: WindowsComponentService.Snapshot(kind, policy.PrivateRoot, request.ProfileId?.ToString("N")));
    }

    private static string AllowedArchive(string path, WindowsManagedRuntimePolicy policy)
    {
        if (!Path.IsPathFullyQualified(path) || !policy.ArchiveRoots.Any(root => WindowsManagedRuntimePolicy.Contains(root, path))) throw new UnauthorizedAccessException();
        WindowsManagedRuntimePolicy.RequireNoLinks(path);
        if (!File.Exists(path) || new FileInfo(path).Length > MaximumArchiveBytes) throw new UnauthorizedAccessException();
        return Path.GetFullPath(path);
    }

    private static async Task<bool> VerifyFrpArchiveIdentityAsync(string directory, WindowsFrpRelease expected)
    {
        var path = Path.Combine(directory, ".helper-archive.json");
        WindowsManagedRuntimePolicy.RequireNoLinks(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 8192) return false;
        RequireProtectedPath(path, directory: false);
        var actual = JsonSerializer.Deserialize<WindowsFrpRelease>(await File.ReadAllBytesAsync(path));
        return actual is not null && actual.Version == expected.Version && actual.Rid == expected.Rid
            && actual.Url == expected.Url && actual.ArchiveFormat == expected.ArchiveFormat
            && actual.Sha256.Length == 64 && (expected.Sha256.Length == 0 || actual.Sha256.Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase));
    }
    private static async Task<bool> VerifyNativeFrpVersionAsync(string directory, string executable, string version)
    {
        using var process = new Process { StartInfo = StartInfo(Path.Combine(directory, executable), directory, ["--version"]) };
        if (!process.Start()) return false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
        try { await process.WaitForExitAsync(deadline.Token); await error; return process.ExitCode == 0 && (await output).Trim() == version.TrimStart('v'); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); return false; }
    }

    private static async Task DownloadAsync(string url, string destination)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = CreateProtectedFile(destination);
        await CopyBoundedAsync(input, output);
    }
    private static async Task CopyBoundedAsync(Stream input, Stream output)
    {
        var buffer = new byte[81920]; long total = 0;
        while (true)
        {
            var count = await input.ReadAsync(buffer);
            if (count == 0) return;
            if ((total += count) > MaximumArchiveBytes) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, count));
        }
    }
    private static void ExtractNginx(string archivePath, string destination, string version, WindowsManagedRuntimePolicy policy)
    {
        using var archive = ZipFile.OpenRead(archivePath); long total = 0;
        foreach (var entry in archive.Entries)
        {
            SafeEntry(entry, ref total);
            if (!entry.FullName.StartsWith("nginx-" + version + "/", StringComparison.Ordinal)) throw new InvalidDataException();
            var target = Path.GetFullPath(Path.Combine(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!WindowsManagedRuntimePolicy.Contains(destination, target)) throw new InvalidDataException();
            if (entry.FullName.EndsWith('/')) { ProtectDirectory(target, policy); continue; }
            if (Regex.IsMatch(target, "\\.(exe|dll|cmd|bat|ps1)$", RegexOptions.IgnoreCase)
                && entry.FullName != $"nginx-{version}/nginx.exe") throw new InvalidDataException();
            ProtectDirectory(Path.GetDirectoryName(target)!, policy);
            using var input = entry.Open();
            using var output = CreateProtectedFile(target, NginxFileSecurity(policy, Path.Combine(destination, "nginx-" + version), target));
            input.CopyTo(output);
        }
        if (!File.Exists(Path.Combine(destination, "nginx-" + version, "nginx.exe"))
            || !File.Exists(Path.Combine(destination, "nginx-" + version, "conf", "nginx.conf"))) throw new InvalidDataException();
    }
    private static void ExtractFrp(string archivePath, string destination, WindowsManagedRuntimePolicy policy)
    {
        using var archive = ZipFile.OpenRead(archivePath); long total = 0; var found = new HashSet<string>();
        foreach (var entry in archive.Entries)
        {
            SafeEntry(entry, ref total);
            var leaf = Path.GetFileName(entry.FullName);
            if (leaf is not ("frpc.exe" or "frps.exe")) continue;
            if (!found.Add(leaf)) throw new InvalidDataException();
            using var input = entry.Open();
            using var output = CreateProtectedFile(Path.Combine(destination, leaf));
            input.CopyTo(output);
        }
        if (found.Count != 2) throw new InvalidDataException();
    }
    private static void SafeEntry(ZipArchiveEntry entry, ref long total)
    {
        if (entry.FullName.Length == 0 || entry.FullName.Contains('\\') || entry.FullName.Contains(':')
            || entry.FullName.StartsWith('/') || entry.FullName.Split('/').Any(x => x is "." or "..")
            || (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000
            || entry.Length < 0 || (total += entry.Length) > MaximumArchiveBytes) throw new InvalidDataException();
    }
    private static async Task SaveIntegrityAsync(string root, string[] binaries)
    {
        var hashes = new Dictionary<string, string>();
        foreach (var binary in binaries) hashes[binary] = Convert.ToHexString(await HashAsync(Path.Combine(root, binary)));
        await AtomicWriteAsync(Path.Combine(root, IntegrityFile), JsonSerializer.SerializeToUtf8Bytes(hashes));
    }
    internal static async Task<bool> VerifyIntegrityAsync(string root, string binary)
    {
        WindowsManagedRuntimePolicy.RequireNoLinks(root);
        var manifest = Path.Combine(root, IntegrityFile); var executable = Path.Combine(root, binary);
        if (!File.Exists(manifest) || !File.Exists(executable)) return false;
        WindowsManagedRuntimePolicy.RequireNoLinks(manifest); WindowsManagedRuntimePolicy.RequireNoLinks(executable);
        RequireProtectedPath(root, directory: true);
        RequireProtectedPath(manifest, directory: false);
        RequireProtectedPath(executable, directory: false);
        var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(manifest));
        if (hashes is null || !hashes.TryGetValue(binary, out var expected)) return false;
        var actual = await HashAsync(executable);
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected), actual);
    }
    private static async Task<byte[]> HashAsync(string path)
    { await using var input = File.OpenRead(path); return await SHA256.HashDataAsync(input); }
    private static void ProtectDirectory(string path, WindowsManagedRuntimePolicy policy, bool privateConfiguration = false)
    {
        WindowsManagedRuntimePolicy.RequireNoLinks(path);
        var parentDirectory = Path.GetDirectoryName(path);
        if (parentDirectory is not null && !Directory.Exists(parentDirectory)) ProtectDirectory(parentDirectory, policy, privateConfiguration);
        for (var parent = Path.GetDirectoryName(path); parent is not null
            && (WindowsManagedRuntimePolicy.Contains(policy.PrivateRoot, parent) || WindowsManagedRuntimePolicy.Contains(policy.NginxRoot, parent));
            parent = Path.GetDirectoryName(parent))
            ApplyDirectoryProtection(parent, policy, privateConfiguration
                && WindowsManagedRuntimePolicy.Contains(Path.Combine(policy.PrivateRoot, "frp", "config"), parent));
        ApplyDirectoryProtection(path, policy, privateConfiguration);
    }
    private static void ApplyDirectoryProtection(string path, WindowsManagedRuntimePolicy policy, bool privateConfiguration)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.SetOwner(administrators);
        foreach (var sid in new[] { new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), administrators })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (!privateConfiguration)
            foreach (var sid in policy.ReaderSids.Distinct())
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.ReadAndExecute,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var directory = new DirectoryInfo(path);
        if (directory.Exists) directory.SetAccessControl(security);
        else directory.Create(security);
    }
    private static void ProtectOwnedTree(string root, WindowsManagedRuntimePolicy policy)
    {
        ProtectDirectory(root, policy);
        foreach (var path in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            ProtectDirectory(path, policy);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            SetAdministratorFileOwner(path);
    }
    private static void SetAdministratorFileOwner(string path)
    {
        var file = new FileInfo(path);
        var security = file.GetAccessControl();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        file.SetAccessControl(security);
    }
    // File creation with an explicit DACL cannot rely on the directory's reader ACEs.
    // Decide rights from the final path, including when the physical file is an atomic-write stage.
    internal static FileSecurity NginxFileSecurity(WindowsManagedRuntimePolicy policy, string root, string path)
    {
        var security = AdministratorFileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var rights = string.Equals(Path.Combine(root, "nginx.exe"), path, StringComparison.OrdinalIgnoreCase)
            ? FileSystemRights.ReadAndExecute
            : WindowsManagedRuntimePolicy.Contains(Path.Combine(root, "conf"), path) ? FileSystemRights.Read : 0;
        if (rights != 0)
            foreach (var sid in policy.ReaderSids.Distinct())
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), rights, AccessControlType.Allow));
        return security;
    }

    private static FileSecurity AdministratorFileSecurity()
    {
        var security = new FileSecurity();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.SetOwner(administrators);
        foreach (var sid in new[] { new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), administrators })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }
    private static FileStream CreateProtectedFile(string path, FileSecurity? security = null) =>
        new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 81920, FileOptions.None,
            security ?? AdministratorFileSecurity());
    internal static void RequireProtectedPath(string path, bool directory) =>
        NginxRetainedTree.RequireProtected(path, directory);

    // An unreadable or changing tree must still be preserved. Only publish
    // evidence for a verified same-volume rename with unchanged contents.
    private static NginxRetainedTree.Summary? InspectForRetention(string root)
    {
        try
        {
            var parent = Path.GetDirectoryName(root)!;
            RequireProtectedPath(parent, true);
            RequireProtectedPath(root, true);
            return new NginxRetainedTree(parent).Capture(root, installed: true, witnessed: false).Tree;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { return null; }
    }

    private static void RecordRetention(string retained, Guid id, NginxRetainedTree.Summary? before,
        WindowsManagedRuntimePolicy policy)
    {
        if (before is null) return;
        try
        {
            var tree = new NginxRetainedTree(Path.GetDirectoryName(retained)!);
            RequireProtectedPath(retained, true);
            if (tree.RetainedPath(id) != retained || tree.Capture(retained, installed: false, witnessed: false).Tree != before)
                return;
            var security = AdministratorFileSecurity();
            security.SetAccessRuleProtection(true, false);
            foreach (var sid in policy.ReaderSids.Distinct())
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.Read, AccessControlType.Allow));
            using var stream = CreateProtectedFile(Path.Combine(retained, NginxRetainedTree.Witness), security);
            JsonSerializer.Serialize(stream, new NginxRetainedTree.Receipt(id, before));
            stream.Flush(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { /* Incomplete or absent evidence cannot authorize disposal. */ }
    }
    private static void RequireTreeWithoutLinks(string root)
    {
        WindowsManagedRuntimePolicy.RequireNoLinks(root);
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)) WindowsManagedRuntimePolicy.RequireNoLinks(path);
    }
    private static async Task AtomicWriteAsync(string path, byte[] bytes, FileSecurity? security = null)
    {
        WindowsManagedRuntimePolicy.RequireNoLinks(path);
        var stage = path + ".helper-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var output = CreateProtectedFile(stage, security)) await output.WriteAsync(bytes);
            File.Move(stage, path, overwrite: true);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
    private static async Task<PrivilegedOperationResult> NginxCommandAsync(string root, string[] arguments)
        => await RunAsync(Path.Combine(root, "nginx.exe"), root, new[] { "-p", root.Replace('\\', '/') + "/", "-c", "conf/nginx.conf" }.Concat(arguments).ToArray(), checkNginxBind: arguments is ["-t"]);
    internal static int ManagedWorkerCount(ReadOnlyMemory<byte> entry)
    {
        var directives = NginxSyntax.Parse(entry, CancellationToken.None).Directives;
        var workers = directives.Where(d => d.Name.Value == "worker_processes").ToArray();
        if (workers.Length == 0 && !directives.Any(d => d.Name.Value == "include")) return 1;
        if (workers is not [{ Name: { Quoted: false, Escaped: false }, Block: null,
                Arguments: [{ Quoted: false, Escaped: false, Value: var value }] }] ||
            value.Length is < 1 or > 2 || value[0] == '0' || !value.All(char.IsAsciiDigit) ||
            !int.TryParse(value, out var count) || !NginxWindowsWorker.CanReload(count)) return 0;
        return count;
    }

    private static async Task<PrivilegedOperationResult> ReloadNginxAsync(string root)
    {
        var unknown = Failure(PrivilegedProblemCode.RecoveryRequired);
        var executable = Path.Combine(root, "nginx.exe");
        var entry = Path.Combine(root, "conf", "nginx.conf");
        using var binary = File.OpenRead(executable);
        using var config = File.OpenRead(entry);
        if (config.Length > 16 * 1024 * 1024 || !await VerifyIntegrityAsync(root, "nginx.exe")) return unknown;
        var bytes = new byte[checked((int)config.Length)];
        await config.ReadExactlyAsync(bytes);
        var count = ManagedWorkerCount(bytes);
        if (count == 0 || WindowsComponentService.ReadVerifiedProcess(ComponentKind.Nginx, root) is not { } state)
            return unknown;
        using var master = Process.GetProcessById(state.ProcessId);
        _ = master.SafeHandle;
        bool VerifyMaster() => !master.HasExited && master.StartTime.ToUniversalTime() == state.StartedAt &&
            WindowsComponentService.NginxStatus(root) == true &&
            WindowsComponentService.ReadVerifiedProcess(ComponentKind.Nginx, root) is { } current &&
            current.ProcessId == state.ProcessId && current.StartedAt == state.StartedAt;

        return await NginxWindowsWorker.ReloadManagedAsync(master, executable, count, VerifyMaster,
            async _ => (await NginxCommandAsync(root, ["-s", "reload"])).Success, CancellationToken.None)
            ? new PrivilegedOperationResult(true) : unknown;
    }

    private static async Task<PrivilegedOperationResult> StartNginxAsync(string root)
    {
        if (NginxRunning(root)) return new PrivilegedOperationResult(true);
        var test = await NginxCommandAsync(root, ["-t"]);
        if (!test.Success) return test;
        await WindowsComponentService.InstallAsync(ComponentKind.Nginx, root, Path.Combine(root, "nginx.exe"), Path.Combine(root, "conf", "nginx.conf"), true);
        await WindowsComponentService.StartAsync(ComponentKind.Nginx, root);
        return new PrivilegedOperationResult(true);
    }
    private static async Task<PrivilegedOperationResult> RestartNginxAsync(string root)
    {
        await WindowsComponentService.StopAsync(ComponentKind.Nginx, root);
        return await StartNginxAsync(root);
    }
    private static bool NginxRunning(string root) => WindowsComponentService.Snapshot(ComponentKind.Nginx, root).Running;
    private static ProcessStartInfo StartInfo(string executable, string directory, string[] arguments, bool redirect = true)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = redirect, RedirectStandardError = redirect };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }
    private static async Task<PrivilegedOperationResult> RunAsync(string executable, string directory, string[] arguments, bool checkNginxBind = false)
    {
        using var process = new Process { StartInfo = StartInfo(executable, directory, arguments) };
        if (!process.Start()) return Failure(PrivilegedProblemCode.InternalError);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var error = ReadCommandErrorAsync(process.StandardError, checkNginxBind);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            await output;
            var bindPort = await error;
            return process.ExitCode == 0 ? new PrivilegedOperationResult(true)
                : bindPort is int port ? new PrivilegedOperationResult(false, process.ExitCode,
                    Error: port.ToString(System.Globalization.CultureInfo.InvariantCulture), ProblemCode: PrivilegedProblemCode.Conflict)
                : Failure(PrivilegedProblemCode.InvalidRequest);
        }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); return Failure(PrivilegedProblemCode.TimedOut); }
    }
    private static async Task<int?> ReadCommandErrorAsync(StreamReader error, bool checkNginxBind)
    {
        int? port = null;
        if (checkNginxBind)
        {
            // Keep only a bounded prefix and return the port, never native output.
            var buffer = new char[8192];
            var count = await error.ReadBlockAsync(buffer.AsMemory());
            var match = Regex.Match(new string(buffer, 0, count),
                @"(?m)^nginx: \[emerg\] bind\(\) to [^\r\n ]+:([0-9]{1,5}) failed \((?:10013|10048):");
            if (match.Success && int.TryParse(match.Groups[1].Value, out var parsed) && parsed is > 0 and <= 65535)
                port = parsed;
        }
        var discard = new char[4096];
        while (await error.ReadAsync(discard.AsMemory()) != 0) { }
        return port;
    }

    private static async Task<PrivilegedOperationResult> StopNginxAsync(string root)
    {
        await WindowsComponentService.StopAsync(ComponentKind.Nginx, root);
        return new PrivilegedOperationResult(true);
    }
    internal static void ValidateNginxText(string text, WindowsManagedRuntimePolicy policy)
        => WindowsRuntimeConfigurationWriter.ValidateNginx(text, policy.NginxRoot);
    private static PrivilegedOperationResult Failure(PrivilegedProblemCode code) => new(false, 1, ProblemCode: code);
}
