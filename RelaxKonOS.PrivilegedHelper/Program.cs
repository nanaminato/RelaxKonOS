using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SambaServiceEntry = RelaxKonOS.Server.FileServices.SambaServiceEntry;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

if (args.FirstOrDefault() == "runtime-source")
    return await RuntimeSourceCommand.RunAsync(args[1..]);

if (OperatingSystem.IsLinux() && args is [LinuxMihomoProbeWitness.WorkerArgument, var probeOperation])
{
    if (!LinuxMihomoProbeWitness.HardenWorker())
        return 77;
    return Guid.TryParseExact(probeOperation, "D", out var id) && id != Guid.Empty
        ? await RelaxKonOS.Server.Proxy.Mihomo.MihomoVersionWorker.RunAsync(id) : 64;
}

if (OperatingSystem.IsLinux() && args is [LinuxMihomoProbeWitness.WorkerArgument, var hostedProbe, "socket"])
{
    if (!LinuxMihomoProbeWitness.HardenWorker()) return 77;
    return Guid.TryParseExact(hostedProbe, "D", out var id) && id != Guid.Empty
        ? await RelaxKonOS.Server.Proxy.Mihomo.MihomoVersionWorker.RunHostedAsync(id, new LinuxUnixSocketFileSystem().EffectiveUserId) : 64;
}

if (OperatingSystem.IsLinux() && args is ["--mihomo-version-witness", var witnessAction, var witnessOperation, var witnessUid])
    return await LinuxMihomoProbeWitness.RunCommandAsync(witnessAction, witnessOperation, witnessUid);

if (OperatingSystem.IsLinux() && args is [LinuxMihomoArchiveHost.RestoredStartSenderArgument, var restoredStart, var restoredBoot, var restoredCookie])
{
    if (!Guid.TryParseExact(restoredStart, "N", out var operation) || operation == Guid.Empty
                                                                   || !Guid.TryParseExact(restoredBoot, "N", out var boot) || boot == Guid.Empty
                                                                   || !ulong.TryParse(restoredCookie, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var cookie)
                                                                   || cookie == 0) return 64;
    try { await LinuxMihomoArchiveHost.SendRestoredStartAsync(operation, boot, cookie); return 0; }
    catch (Exception error) when (error is RelaxKonOS.ManagedRuntimes.RuntimePolicyException or IOException
                                      or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or TimeoutException
                                      or System.ComponentModel.Win32Exception)
    { return 1; }
}

if (OperatingSystem.IsLinux() && args is [LinuxMihomoArchiveHost.TunLaunchArgument])
{
    try { await LinuxMihomoArchiveHost.LaunchTunAsync(); }
    catch (RelaxKonOS.ManagedRuntimes.RuntimePolicyException error)
    {
        Console.Error.WriteLine(error.ProblemCode);
        return 1;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or OperationCanceledException or System.Net.Sockets.SocketException or JsonException)
    {
        Console.Error.WriteLine("runtime.network_launcher_failed");
        return 1;
    }
    return 1; // A successful exec replaces this process.
}

// Persistent Linux host: root-owned systemd service listening on a local Unix Domain Socket. It
// shares the closed dispatcher with the one-shot worker and the Windows hosts.
if (args.Contains("--linux-service", StringComparer.Ordinal))
    return await LinuxPrivilegedHelperService.RunAsync(args);

if (OperatingSystem.IsWindows() && args.Contains("--component-service", StringComparer.Ordinal))
{
    WindowsComponentService.Run(args);
    return 0;
}
if (OperatingSystem.IsWindows() && args.Contains("--windows-service", StringComparer.Ordinal))
{
    WindowsPrivilegedHelperService.Run(args);
    return 0;
}

if (OperatingSystem.IsWindows() && args.Contains("--console", StringComparer.Ordinal))
{
    try
    {
        await WindowsPrivilegedHelperConsoleHost.RunAsync(args);
        return 0;
    }
    catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or InvalidOperationException or ArgumentException or JsonException or FormatException)
    {
        Console.Error.WriteLine($"Privileged Helper startup failed: {exception.Message}");
        return exception is UnauthorizedAccessException ? 77 : 1;
    }
}

switch (args)
{
    case ["--user-execution"]:
        return await UserExecutionExecutor.RunOneShotAsync();
    case ["--user-terminal"]:
        return await UserExecutionExecutor.RunTerminalAsync();
}

if (args.Length != 0)
{
    Console.Error.WriteLine("Unsupported Privileged Helper entry point.");
    return 64;
}

return await RelaxKonOS.PrivilegedHelper.PrivilegedOperationExecutor.RunOneShotAsync();

namespace RelaxKonOS.PrivilegedHelper
{
    /// <summary>
    /// Closed-set privileged operations shared by the Linux one-shot worker and both Windows hosts.
    /// Host code owns transport, identity and lifecycle; this type never does.
    /// </summary>
    public static partial class PrivilegedOperationExecutor
    {
        public static async Task<int> RunOneShotAsync()
        {
            if (OperatingSystem.IsLinux() && geteuid() != 0)
            {
                await WriteResultAsync(Fail(77, PrivilegedProblemCode.AccessDenied, "root is required"));
                return 77;
            }

            // A root-owned installation configures this list. An empty list deliberately fails closed: a
            // compromised Server account must not turn the file explorer into arbitrary root file I/O.
            var policy = LoadHostPolicy();
            PrivilegedOperationRequest? request;
            try
            {
                request = await ReadRequestAsync(Console.OpenStandardInput());
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException)
            {
                await WriteResultAsync(Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid request"));
                return 64;
            }

            if (request is null)
            {
                await WriteResultAsync(Fail(64, PrivilegedProblemCode.InvalidRequest, "missing request"));
                return 64;
            }

            var result = await ExecuteAsync(request, policy, frame => Console.Out.WriteLineAsync(JsonSerializer.Serialize(frame)));
            await WriteResultAsync(result);
            return result.ExitCode;
        }

        static async Task<PrivilegedOperationResult> ReadFileAsync(string? path, IReadOnlyList<string> roots, long offset, int count)
        {
            var canonical = ValidatePath(path, roots);
            await using var file = OperatingSystem.IsLinux()
                ? RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.OpenRead(canonical)
                : new FileStream(canonical, FileMode.Open, FileAccess.Read, FileShare.Read);
            var chunk = RelaxKonOS.Protocol.UserExecution.UserExecutionFileReads.Read(file,
                Path.GetFileName(canonical), "application/octet-stream", offset, count);
            return new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(chunk, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default)));
        }

        static async Task<PrivilegedOperationResult> WriteFileAsync(string? path, string? contentBase64, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(path, roots);
            var content = DecodeContent(contentBase64);
            if (OperatingSystem.IsLinux())
            {
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WriteAllBytes(canonical, content);
                return FileOutput(FileEntry(RequiredLinuxMetadata(canonical)));
            }
            var directory = Path.GetDirectoryName(canonical);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) throw new DirectoryNotFoundException();
            await File.WriteAllBytesAsync(canonical, content);
            return FileOutput(FileEntry(canonical));
        }

        static PrivilegedOperationResult Delete(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(path, roots);
            if (OperatingSystem.IsLinux())
            {
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Delete(canonical);
                return new PrivilegedOperationResult(true);
            }
            if (Directory.Exists(canonical)) Directory.Delete(canonical, recursive: true);
            else if (File.Exists(canonical)) File.Delete(canonical);
            else throw new FileNotFoundException();
            return new PrivilegedOperationResult(true);
        }

        static PrivilegedOperationResult Rename(string? sourcePath, string? newName, IReadOnlyList<string> roots)
        {
            var source = ValidatePath(sourcePath, roots);
            if (string.IsNullOrWhiteSpace(newName) || newName is "." or ".." || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || newName.Contains(Path.DirectorySeparatorChar) || newName.Contains(Path.AltDirectorySeparatorChar))
                throw new ArgumentException("invalid file name");
            var destination = ValidatePath(Path.Combine(Path.GetDirectoryName(source)!, newName), roots);
            if (OperatingSystem.IsLinux())
            {
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Rename(source, newName);
                return FileOutput(SystemEntry(RequiredLinuxMetadata(destination)));
            }
            if (Directory.Exists(source)) new DirectoryInfo(source).MoveTo(destination);
            else if (File.Exists(source)) File.Move(source, destination);
            else throw new FileNotFoundException();
            return FileOutput(SystemEntry(destination));
        }

        static PrivilegedOperationResult Move(string? sourcePath, string? destinationPath, bool overwrite, IReadOnlyList<string> roots)
        {
            var source = ValidatePath(sourcePath, roots);
            var destination = ValidatePath(destinationPath, roots);
            if (OperatingSystem.IsLinux())
            {
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Move(source, destination, overwrite);
                return FileOutput(SystemEntry(RequiredLinuxMetadata(destination)));
            }
            if (Directory.Exists(source))
            {
                if (Directory.Exists(destination) && overwrite) Directory.Delete(destination, recursive: true);
                Directory.Move(source, destination);
            }
            else if (File.Exists(source)) File.Move(source, destination, overwrite);
            else throw new FileNotFoundException();
            return FileOutput(SystemEntry(destination));
        }

        static PrivilegedOperationResult Copy(string? sourcePath, string? destinationPath, bool overwrite, IReadOnlyList<string> roots)
        {
            var source = ValidatePath(sourcePath, roots);
            var destination = ValidatePath(destinationPath, roots);
            if (OperatingSystem.IsLinux())
            {
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Copy(source, destination, overwrite);
                return FileOutput(SystemEntry(RequiredLinuxMetadata(destination)));
            }
            if (Directory.Exists(source))
            {
                if (Directory.Exists(destination) && overwrite) Directory.Delete(destination, recursive: true);
                CopyDirectory(source, destination, roots);
            }
            else if (File.Exists(source)) File.Copy(source, destination, overwrite);
            else throw new FileNotFoundException();
            return FileOutput(SystemEntry(destination));
        }

        static async Task<PrivilegedOperationResult> UploadAsync(string? targetDirectoryPath, string? fileName, string? contentBase64, IReadOnlyList<string> roots)
        {
            var directory = ValidatePath(targetDirectoryPath, roots);
            if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
                throw new ArgumentException("invalid file name");
            var target = ValidatePath(Path.Combine(directory, fileName), roots);
            if (OperatingSystem.IsLinux())
            {
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WriteAllBytes(target, DecodeContent(contentBase64));
                return FileOutput(FileEntry(RequiredLinuxMetadata(target)));
            }
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException();
            await File.WriteAllBytesAsync(target, DecodeContent(contentBase64));
            return FileOutput(FileEntry(target));
        }

        static PrivilegedOperationResult CreateDirectory(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(path, roots);
            if (OperatingSystem.IsLinux())
            {
                if (RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is not null)
                    return Fail(17, PrivilegedProblemCode.Conflict, "directory already exists");
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateDirectory(canonical);
                return new PrivilegedOperationResult(true);
            }
            if (Directory.Exists(canonical)) return Fail(17, PrivilegedProblemCode.Conflict, "directory already exists");
            Directory.CreateDirectory(canonical);
            return new PrivilegedOperationResult(true);
        }

// ---- Resumable upload staging --------------------------------------------------------------------
// These two operations exist so a large upload into a protected directory does not need a request that
// carries the whole file: the single-request route is capped by MaximumFileContentBytes. Their shapes are
// deliberately narrower than FileWrite/FileMove, so they cannot become a "write any path as
// administrator" primitive even if the Server side is compromised:
//   * the target of a chunk must be a staging file, recognisable by its own name;
//   * the destination of a commit is a file-name component inside the staging file's own directory.

        /// <summary>Suffix of a session staging file. Mirrors the shared protocol constant; the Helper does not
        /// reference the protocol project's file-upload types.</summary>
        const string StagingExtension = ".rkup";

        /// <summary>Hex length of the session id embedded in a staging file name.</summary>
        const int StagingSessionIdLength = 32;

        static async Task<PrivilegedOperationResult> AppendUploadChunkAsync(string? stagingPath, long? offset, string? contentBase64, IReadOnlyList<string> roots)
        {
            var canonical = ValidateStagingPath(stagingPath, roots);
            if (offset is null or < 0) throw new ArgumentException("a non-negative offset is required");
            var content = DecodeContent(contentBase64);
            if (OperatingSystem.IsLinux())
            {
                var length = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.AppendStaging(canonical,
                    offset.Value, content.Length, content);
                return new PrivilegedOperationResult(true, Offset: length);
            }
            await using (var file = new FileStream(canonical, FileMode.Open, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                // The offset is verified rather than trusted: a mismatch must not silently corrupt the file,
                // because the Server advances its session offset from the value returned here.
                if (file.Length > offset.Value)
                {
                    // The Server may have stopped after a chunk write but before persisting its offset.
                    // Discard only those unconfirmed bytes; a shorter file still signals lost confirmed data.
                    file.SetLength(offset.Value);
                    await file.FlushAsync();
                }
                if (file.Length != offset.Value) return Fail(74, PrivilegedProblemCode.Conflict, "staging length does not match the requested offset");
                file.Position = offset.Value;
                await file.WriteAsync(content);
                await file.FlushAsync();
                return new PrivilegedOperationResult(true, Offset: file.Length);
            }
        }

        static PrivilegedOperationResult CommitUpload(string? stagingPath, string? fileName, IReadOnlyList<string> roots)
        {
            var staging = ValidateStagingPath(stagingPath, roots);
            if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".."
                                                    || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                                                    || fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
                throw new ArgumentException("invalid file name");
            var directory = Path.GetDirectoryName(staging);
            if (string.IsNullOrEmpty(directory)) throw new ArgumentException("staging path has no directory");
            // The destination is derived from the staging file's own directory, never accepted as a path, so a
            // caller cannot aim the rename somewhere the staging file does not already live.
            var destination = ValidatePath(Path.Combine(directory, fileName), roots);
            if (OperatingSystem.IsLinux())
                return FileOutput(FileEntry(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CommitStagingFile(staging, destination)));
            if (!File.Exists(staging)) throw new FileNotFoundException();
            File.Move(staging, destination, overwrite: true);
            return FileOutput(FileEntry(destination));
        }

        static string ValidateStagingPath(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(path, roots);
            if (!IsStagingFileName(Path.GetFileName(canonical))) throw new UnauthorizedAccessException();
            return canonical;
        }

        static bool IsStagingFileName(string fileName)
        {
            if (fileName.Length <= StagingSessionIdLength + 1 || fileName[0] != '.'
                                                              || !fileName.EndsWith(StagingExtension, StringComparison.Ordinal)) return false;
            var body = fileName.AsSpan(1, fileName.Length - 1 - StagingExtension.Length);
            var dot = body.LastIndexOf('.');
            if (dot < 0) return false;
            var candidate = body[(dot + 1)..];
            if (candidate.Length != StagingSessionIdLength) return false;
            foreach (var character in candidate)
                if (!Uri.IsHexDigit(character) || char.IsUpper(character)) return false;
            return true;
        }

        static byte[] DecodeContent(string? contentBase64)
        {
            if (contentBase64 is null) throw new ArgumentException("content is required");
            if (contentBase64.Length > ((PrivilegedOperationProtocol.MaximumFileContentBytes + 2) / 3 * 4))
                throw new ArgumentException("content too large");
            var content = Convert.FromBase64String(contentBase64);
            if (content.Length > PrivilegedOperationProtocol.MaximumFileContentBytes) throw new ArgumentException("content too large");
            return content;
        }

        static string ValidatePath(string? path, IReadOnlyList<string> roots)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new ArgumentException("absolute path is required");
            var canonical = Path.GetFullPath(path);
            var root = roots.FirstOrDefault(candidate => IsWithin(canonical, candidate));
            if (root is null) throw new UnauthorizedAccessException();
            EnsureNoReparsePoints(root, canonical);
            return canonical;
        }

        static void EnsureNoReparsePoints(string root, string path)
        {
            // Existing path components must all be real directories/files. This closes the common
            // "approved root/subdir -> symlink -> /etc" traversal before performing the mutation.
            var current = root;
            ThrowIfReparsePoint(current);
            var relative = Path.GetRelativePath(root, path);
            foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (!File.Exists(current) && !Directory.Exists(current)) break;
                ThrowIfReparsePoint(current);
            }
        }

        static void ThrowIfReparsePoint(string path)
        {
            if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException();
        }

        static bool IsWithin(string path, string root) => string.Equals(path, root, GetPathComparison())
                                                          || path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, GetPathComparison());

        /// <summary>
        /// Reads the root-owned installation policy shared by the one-shot worker and the persistent Linux
        /// service. It is a method, not configuration, so a caller cannot supply or widen it.
        /// </summary>
        public static PrivilegedOperationPolicy LoadHostPolicy() => new(
            LoadAllowedRoots("/etc/relaxkonos/privileged-helper-roots"),
            LoadAllowedRoots("/etc/relaxkonos/privileged-helper-roots-administrator"),
            LoadAllowedRoots("/etc/relaxkonos/privileged-helper-roots-root"),
            LoadAllowedServices());

        static IReadOnlyList<string> LoadAllowedRoots(string policyPath)
        {
            // Policy comes only from root-owned installation files, never a caller process environment.
            var configured = File.Exists(policyPath)
                ? File.ReadAllText(policyPath)
                : string.Empty;
            return configured.Split([Path.PathSeparator, '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => !line.StartsWith('#'))
                .Where(Path.IsPathFullyQualified).Select(Path.GetFullPath).Distinct(GetPathComparer()).ToArray();
        }

        static void CopyDirectory(string source, string destination, IReadOnlyList<string> roots)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                var target = ValidatePath(Path.Combine(destination, Path.GetFileName(file)), roots);
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new UnauthorizedAccessException();
                File.Copy(file, target, overwrite: false);
            }
            foreach (var directory in Directory.EnumerateDirectories(source))
            {
                if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new UnauthorizedAccessException();
                CopyDirectory(directory, ValidatePath(Path.Combine(destination, Path.GetFileName(directory)), roots), roots);
            }
        }

        static async Task<PrivilegedOperationResult> ApplyNativeServiceActionAsync(string? serviceId, PrivilegedServiceAction? action, IReadOnlyList<string> allowedServiceIds)
        {
            var iisStop = OperatingSystem.IsWindows() && action == PrivilegedServiceAction.Stop
                                                      && string.Equals(serviceId, RelaxKonOS.Protocol.ProcessGuardian.NativeServiceTargets.IisWebPublishing, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(serviceId) || action is null || !IsServiceId(serviceId)
                || (!allowedServiceIds.Contains(serviceId, StringComparer.OrdinalIgnoreCase) && !iisStop))
                return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "service action is not allowed");
            if (OperatingSystem.IsWindows()) return await WindowsNativeServiceActions.ApplyAsync(serviceId, action.Value);
            if (serviceId.Equals(LinuxMihomoArchiveHost.Unit, StringComparison.OrdinalIgnoreCase)
                || serviceId.Equals("relaxkonos-mihomo", StringComparison.OrdinalIgnoreCase))
                return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "Mihomo requires its runtime service operation");
            var command = action.Value switch
            {
                PrivilegedServiceAction.Start => "start",
                PrivilegedServiceAction.Stop => "stop",
                PrivilegedServiceAction.Restart => "restart",
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            };
            const string fileName = "/usr/bin/systemctl";
            var arguments = new[] { command, serviceId };
            using var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo(fileName)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                },
            };
            TrustedProcessEnvironment.Apply(process.StartInfo);
            foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
            if (!process.Start()) return Fail(69, PrivilegedProblemCode.HelperUnavailable, "service manager could not start");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? new PrivilegedOperationResult(true) : Fail(1, PrivilegedProblemCode.InternalError, "service action failed");
        }

        static bool IsServiceId(string serviceId) => serviceId.Length is > 0 and <= 256
                                                     && serviceId.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or '@');

        static IReadOnlyList<string> LoadAllowedServices()
        {
            const string policyPath = "/etc/relaxkonos/privileged-services";
            var configured = File.Exists(policyPath) ? File.ReadAllText(policyPath)
                : string.Empty;
            return configured.Split(['\r', '\n', Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(IsServiceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static async Task<PrivilegedOperationResult> ApplyNginxSystemServiceActionAsync(NginxSystemServiceAction? action)
        {
            if (!OperatingSystem.IsLinux() || action is null) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx system service operation is unavailable");
            var arguments = action.Value switch
            {
                NginxSystemServiceAction.Reload => new[] { "reload", "nginx.service" },
                NginxSystemServiceAction.Enable => new[] { "enable", "nginx.service" },
                NginxSystemServiceAction.Disable => new[] { "disable", "nginx.service" },
                NginxSystemServiceAction.EnableAndStart => new[] { "enable", "--now", "nginx.service" },
                NginxSystemServiceAction.DisableAndStop => new[] { "disable", "--now", "nginx.service" },
                _ => null,
            };
            if (arguments is null) return Fail(65, PrivilegedProblemCode.InvalidRequest, "This Nginx action requires a tracked lifecycle operation");
            await NginxServiceGate.WaitAsync();
            try { return await RunFixedCommandAsync("/usr/bin/systemctl", arguments, TimeSpan.FromSeconds(30), "nginx service operation failed"); }
            finally { NginxServiceGate.Release(); }
        }

        static async Task<PrivilegedOperationResult> ApplyProxyMihomoServiceActionAsync(ProxyMihomoServiceAction? action)
        {
            if (OperatingSystem.IsWindows()) return await WindowsMihomoServiceManager.ApplyAsync(action);
            if (!OperatingSystem.IsLinux() || action is null) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "proxy system service operation is unavailable");
            var arguments = action.Value switch
            {
                ProxyMihomoServiceAction.DaemonReload => new[] { "daemon-reload" },
                ProxyMihomoServiceAction.Enable => new[] { "enable", "relaxkonos-mihomo.service" },
                ProxyMihomoServiceAction.Disable => new[] { "disable", "relaxkonos-mihomo.service" },
                ProxyMihomoServiceAction.Start => new[] { "start", "relaxkonos-mihomo.service" },
                ProxyMihomoServiceAction.Stop => new[] { "stop", "relaxkonos-mihomo.service" },
                ProxyMihomoServiceAction.Restart => new[] { "restart", "relaxkonos-mihomo.service" },
                ProxyMihomoServiceAction.TryRestart => new[] { "try-restart", "relaxkonos-mihomo.service" },
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            };
            return await MihomoRuntimeLifecycle.Create().RunDirectServiceAsync(() =>
                RunFixedCommandAsync("/usr/bin/systemctl", arguments, Timeout.InfiniteTimeSpan, "proxy service operation failed"));
        }

        static async Task<PrivilegedOperationResult> InstallProxyMihomoSystemServiceAsync()
        {
            if (OperatingSystem.IsWindows()) return await WindowsMihomoServiceManager.InstallAsync();
            if (!OperatingSystem.IsLinux()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "proxy system service operation is unavailable");
            return await MihomoRuntimeLifecycle.Create().RunDirectServiceAsync(async () =>
            {
                var staging = LinuxMihomoArchiveHost.UnitPath + ".new";
                await File.WriteAllTextAsync(staging, LinuxMihomoArchiveHost.DirectUnit);
                File.Move(staging, LinuxMihomoArchiveHost.UnitPath, overwrite: true);
                return new PrivilegedOperationResult(true);
            });
        }

        static async Task<PrivilegedOperationResult> RemoveProxyMihomoSystemServiceAsync()
        {
            if (OperatingSystem.IsWindows()) return await WindowsMihomoServiceManager.RemoveAsync();
            if (!OperatingSystem.IsLinux()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "proxy system service operation is unavailable");
            return await MihomoRuntimeLifecycle.Create().RunDirectServiceAsync(() =>
            {
                File.Delete(LinuxMihomoArchiveHost.UnitPath);
                return Task.FromResult(new PrivilegedOperationResult(true));
            });
        }

        static async Task<PrivilegedOperationResult> InstallNginxPackageAsync(string? version)
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/apt-get")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx package operation is unavailable");
            if (!string.IsNullOrWhiteSpace(version) && !System.Text.RegularExpressions.Regex.IsMatch(version, "^[0-9][0-9A-Za-z.+:~\\-]{0,127}$"))
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid nginx package version");
            var update = await RunAptAsync( ["update"], TimeSpan.FromMinutes(10), "nginx package update failed");
            if (!update.Success) return update;
            var package = string.IsNullOrWhiteSpace(version) ? "nginx" : "nginx=" + version.Trim();
            return await RunAptAsync( ["install", "--yes", "--no-install-recommends", package, "acl"], TimeSpan.FromMinutes(10), "nginx package install failed");
        }

        static Task<PrivilegedOperationResult> UninstallNginxPackageAsync() => !OperatingSystem.IsLinux() || !File.Exists("/usr/bin/apt-get")
            ? Task.FromResult(Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx package operation is unavailable"))
            : RunFixedCommandAsync("/usr/bin/dpkg", ["--remove", "nginx"], TimeSpan.FromMinutes(10), "nginx package uninstall failed");

        /// <summary>
        /// Read-only. Asks the host package manager which Nginx package it would install and which exact
        /// artifacts that transaction would fetch, so a caller can freeze that identity. No index update,
        /// no download, no install, and no source is added or changed.
        /// </summary>
        static Task<PrivilegedOperationResult> TestNginxConfigurationAsync() => !OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/nginx")
            ? Task.FromResult(Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx configuration test is unavailable"))
            : RunFixedCommandWithOutputAsync("/usr/sbin/nginx", ["-t"], "nginx configuration test failed");

        static async Task<PrivilegedOperationResult> GetNginxRuntimeStatusAsync()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/systemctl"))
                return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx runtime status is unavailable");

            // A manually started system Nginx may not be known to systemd, while the default PID file
            // still identifies the running master process. Check both fixed, system-owned sources.
            var service = await RunFixedCommandAsync("/usr/bin/systemctl", ["is-active", "--quiet", "nginx.service"],
                TimeSpan.FromSeconds(10), "nginx service is inactive");
            if (service.Success) return new PrivilegedOperationResult(true, NginxRunning: true);

            try
            {
                const string pidPath = "/run/nginx.pid";
                if (!File.Exists(pidPath) || !int.TryParse(File.ReadAllText(pidPath).Trim(), out var pid) || pid <= 0)
                    return new PrivilegedOperationResult(true, NginxRunning: false);
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return new PrivilegedOperationResult(true, NginxRunning: !process.HasExited
                                                                         && (string.Equals(process.ProcessName, "nginx", StringComparison.OrdinalIgnoreCase)
                                                                             || process.ProcessName.StartsWith("nginx:", StringComparison.OrdinalIgnoreCase)));
            }
            catch (ArgumentException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
            catch (InvalidOperationException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
            catch (System.ComponentModel.Win32Exception) { return new PrivilegedOperationResult(true, NginxRunning: false); }
            catch (IOException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
            catch (UnauthorizedAccessException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
        }

        static async Task<PrivilegedOperationResult> WriteNginxManagedFileAsync(string? path, string? contentBase64)
        {
            var destination = ValidateNginxManagedFile(path);
            var content = DecodeContent(contentBase64);
            var directory = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(directory);
            EnsureNginxCanTraverseStaticSiteRoot(destination);
            var temporary = Path.Combine(directory, ".relaxkonos-write-" + Guid.NewGuid().ToString("N"));
            try
            {
                await File.WriteAllBytesAsync(temporary, content);
                File.Move(temporary, destination, overwrite: true);
                return new PrivilegedOperationResult(true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        static PrivilegedOperationResult ListDirectory(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(path, roots);
            if (OperatingSystem.IsLinux())
            {
                var anchoredResult = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WithAnchoredDirectory(canonical, anchored =>
                {
                    var directory = new DirectoryInfo(anchored);
                    var directories = directory.EnumerateDirectories().Select(item => SystemEntry(RequiredLinuxMetadata(Path.Combine(canonical, item.Name)))).ToArray();
                    var files = directory.EnumerateFiles().Select(item => FileEntry(RequiredLinuxMetadata(Path.Combine(canonical, item.Name)))).ToArray();
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(canonical));
                    return new DirectoryDto(canonical, string.IsNullOrEmpty(name) ? canonical : name, FileSystemEntryType.Directory,
                        directories, files, directory.CreationTimeUtc, directory.LastWriteTimeUtc);
                });
                return FileOutput(anchoredResult);
            }
            var directory = new DirectoryInfo(canonical);
            if (!directory.Exists) throw new DirectoryNotFoundException(canonical);
            var directories = directory.EnumerateDirectories().Select(item => new FileSystemEntryDto(
                item.FullName, item.Name, null, FileSystemEntryType.Directory, item.CreationTimeUtc, item.LastWriteTimeUtc,
                item.LastAccessTimeUtc, item.Attributes.HasFlag(FileAttributes.Hidden), item.Attributes.HasFlag(FileAttributes.System), "inode/directory")).ToArray();
            var files = directory.EnumerateFiles().Select(item => new FileEntryDto(
                item.FullName, item.Name, string.IsNullOrEmpty(item.Extension) ? null : item.Extension[1..].ToLowerInvariant(), item.Length,
                item.CreationTimeUtc, item.LastWriteTimeUtc, item.LastAccessTimeUtc, item.Attributes.HasFlag(FileAttributes.Hidden),
                item.Attributes.HasFlag(FileAttributes.System), "application/octet-stream")).ToArray();
            var result = new DirectoryDto(directory.FullName, directory.Name, FileSystemEntryType.Directory, directories, files,
                directory.CreationTimeUtc, directory.LastWriteTimeUtc);
            return new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(result))));
        }

        static PrivilegedOperationResult GetSpecialLocations(string? home, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(home, roots);
            if (OperatingSystem.IsLinux())
            {
                if (RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is not { IsDirectory: true })
                    throw new DirectoryNotFoundException();
                var anchoredCandidates = new[]
                {
                    (SpecialFolderKind.Home, "主目录", canonical), (SpecialFolderKind.Desktop, "桌面", Path.Combine(canonical, "Desktop")),
                    (SpecialFolderKind.Documents, "文档", Path.Combine(canonical, "Documents")), (SpecialFolderKind.Downloads, "下载", Path.Combine(canonical, "Downloads")),
                    (SpecialFolderKind.Pictures, "图片", Path.Combine(canonical, "Pictures")), (SpecialFolderKind.Music, "音乐", Path.Combine(canonical, "Music")),
                    (SpecialFolderKind.Videos, "视频", Path.Combine(canonical, "Videos")),
                };
                return FileOutput(anchoredCandidates.Where(item => RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(item.Item3) is { IsDirectory: true })
                    .Select(item => new SpecialLocationDto(item.Item1, item.Item2, item.Item3)).ToArray());
            }
            if (!Directory.Exists(canonical)) throw new DirectoryNotFoundException();
            var candidates = new[]
            {
                (SpecialFolderKind.Home, "主目录", canonical),
                (SpecialFolderKind.Desktop, "桌面", Path.Combine(canonical, "Desktop")),
                (SpecialFolderKind.Documents, "文档", Path.Combine(canonical, "Documents")),
                (SpecialFolderKind.Downloads, "下载", Path.Combine(canonical, "Downloads")),
                (SpecialFolderKind.Pictures, "图片", Path.Combine(canonical, "Pictures")),
                (SpecialFolderKind.Music, "音乐", Path.Combine(canonical, "Music")),
                (SpecialFolderKind.Videos, "视频", Path.Combine(canonical, "Videos")),
            };
            return FileOutput(candidates.Where(item => Directory.Exists(item.Item3))
                .Select(item => new SpecialLocationDto(item.Item1, item.Item2, item.Item3)).ToArray());
        }

        static PrivilegedOperationResult GetInfo(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(path, roots);
            if (OperatingSystem.IsLinux())
                return FileOutput(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is { } metadata
                    ? SystemEntry(metadata) : null);
            return FileOutput(File.Exists(canonical) || Directory.Exists(canonical) ? SystemEntry(canonical) : null);
        }

        static PrivilegedOperationResult GetProperties(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidatePath(path, roots);
            if (OperatingSystem.IsLinux())
                return FileOutput(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is { } metadata
                    ? Properties(metadata) : null);
            if (!File.Exists(canonical) && !Directory.Exists(canonical)) return FileOutput<FilePropertiesDto?>(null);
            var info = new FileInfo(canonical);
            var attributes = File.GetAttributes(canonical);
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            var mode = OperatingSystem.IsLinux() ? (int)File.GetUnixFileMode(canonical) : (int?)null;
            return FileOutput(new FilePropertiesDto(canonical, Path.GetFileName(canonical),
                isDirectory ? FileSystemEntryType.Directory : FileSystemEntryType.File,
                isDirectory ? null : info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc, info.LastAccessTimeUtc,
                mode is { } value ? Convert.ToString(value, 8) : attributes.ToString(), attributes.ToString(), mode, null, null));
        }

        static PrivilegedOperationResult SetUnixOwnership(string? path, string owner, string group, bool recursive, IReadOnlyList<string> roots)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
            var canonical = ValidatePath(path, roots);
            return FileOutput(Properties(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.SetUnixOwnership(canonical, owner, group, recursive)));
        }

        static PrivilegedOperationResult SetUnixPermissions(string? path, int? unixMode, bool recursive, IReadOnlyList<string> roots)
        {
            if (!OperatingSystem.IsLinux() || unixMode is null or < 0 or > 0xFFF)
                throw new ArgumentException("invalid Unix mode");
            var canonical = ValidatePath(path, roots);
            if (OperatingSystem.IsLinux())
                return FileOutput(Properties(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.SetUnixFileMode(canonical,
                    (UnixFileMode)unixMode.Value, recursive)));
            if (!File.Exists(canonical) && !Directory.Exists(canonical)) throw new FileNotFoundException();
            File.SetUnixFileMode(canonical, (UnixFileMode)unixMode.Value);
            return GetProperties(canonical, roots);
        }

        static PrivilegedOperationResult GetStagingLength(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidateStagingPath(path, roots);
            if (OperatingSystem.IsLinux())
                return FileOutput(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.StagingLength(canonical));
            return FileOutput(File.Exists(canonical) ? new FileInfo(canonical).Length : -1L);
        }

        static PrivilegedOperationResult DeleteStaging(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidateStagingPath(path, roots);
            return FileOutput(OperatingSystem.IsLinux()
                ? RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.DeleteStagingFile(canonical)
                : ResumableUploadStaging.TryDeleteFile(canonical));
        }

        static PrivilegedOperationResult CreateStaging(string? path, IReadOnlyList<string> roots)
        {
            var canonical = ValidateStagingPath(path, roots);
            if (OperatingSystem.IsLinux())
            {
                RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateStagingFile(canonical);
                return new PrivilegedOperationResult(true);
            }
            if (!Directory.Exists(Path.GetDirectoryName(canonical))) throw new DirectoryNotFoundException();
            using var created = new FileStream(canonical, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return new PrivilegedOperationResult(true);
        }

        static PrivilegedOperationResult FileOutput<T>(T value)
            => new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)));

        static FileEntryDto FileEntry(string path)
        {
            var file = new FileInfo(path);
            return new FileEntryDto(path, file.Name,
                string.IsNullOrEmpty(file.Extension) ? null : file.Extension[1..].ToLowerInvariant(),
                file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc, file.LastAccessTimeUtc,
                file.Attributes.HasFlag(FileAttributes.Hidden), file.Attributes.HasFlag(FileAttributes.System),
                "application/octet-stream");
        }

        static FileEntryDto FileEntry(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata metadata)
            => new(metadata.Path, metadata.Name,
                string.IsNullOrEmpty(Path.GetExtension(metadata.Name)) ? null : Path.GetExtension(metadata.Name)[1..].ToLowerInvariant(),
                checked((long)metadata.Size), metadata.CreatedUtc, metadata.ModifiedUtc, metadata.AccessedUtc,
                metadata.Attributes.HasFlag(FileAttributes.Hidden), metadata.Attributes.HasFlag(FileAttributes.System),
                "application/octet-stream");

        static RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata RequiredLinuxMetadata(string path)
            => RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(path) ?? throw new FileNotFoundException();

        static FileSystemEntryDto SystemEntry(string path)
        {
            if (Directory.Exists(path))
            {
                var item = new DirectoryInfo(path);
                return new FileSystemEntryDto(path, item.Name, null, FileSystemEntryType.Directory,
                    item.CreationTimeUtc, item.LastWriteTimeUtc, item.LastAccessTimeUtc,
                    item.Attributes.HasFlag(FileAttributes.Hidden), item.Attributes.HasFlag(FileAttributes.System), "inode/directory");
            }
            var file = FileEntry(path);
            return new FileSystemEntryDto(file.Path, file.Name, file.Size, FileSystemEntryType.File,
                file.Created, file.Modified, file.Accessed, file.IsHidden, file.IsSystem, file.MimeType);
        }

        static FileSystemEntryDto SystemEntry(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata metadata)
            => new(metadata.Path, metadata.Name, metadata.IsDirectory ? null : checked((long)metadata.Size),
                metadata.IsDirectory ? FileSystemEntryType.Directory : FileSystemEntryType.File,
                metadata.CreatedUtc, metadata.ModifiedUtc, metadata.AccessedUtc,
                metadata.Attributes.HasFlag(FileAttributes.Hidden), metadata.Attributes.HasFlag(FileAttributes.System),
                metadata.IsDirectory ? "inode/directory" : "application/octet-stream");

        static FilePropertiesDto Properties(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata metadata)
        {
            var info = SystemEntry(metadata);
            var mode = (int)metadata.UnixMode;
            return new FilePropertiesDto(info.Path, info.Name, info.Type, info.Size, info.Created, info.Modified, info.Accessed,
                Convert.ToString(mode, 8).PadLeft(4, '0'), metadata.Attributes.ToString(), mode, metadata.Owner, metadata.Group);
        }

        static void EnsureNginxCanTraverseStaticSiteRoot(string destination)
        {
            const string staticSitesRoot = "/var/lib/relaxkonos/webserver/nginx/sites";
            if (!OperatingSystem.IsLinux() || !IsWithin(destination, staticSitesRoot)) return;

            // Keep the RelaxKonOS data root non-listable, but allow the unprivileged Nginx worker to
            // traverse it to the public static-site subtree.  Without this bit Nginx reports its
            // otherwise readable index.html as a 404/permission failure.
            const string dataRoot = "/var/lib/relaxkonos";
            var current = File.GetUnixFileMode(dataRoot);
            File.SetUnixFileMode(dataRoot, current | UnixFileMode.OtherExecute);
        }

        static PrivilegedOperationResult MoveNginxManagedFile(string? sourcePath, string? destinationPath, bool overwrite)
        {
            var source = ValidateNginxManagedFile(sourcePath);
            var destination = ValidateNginxManagedFile(destinationPath);
            if (!File.Exists(source)) throw new FileNotFoundException();
            File.Move(source, destination, overwrite);
            return new PrivilegedOperationResult(true);
        }

        static PrivilegedOperationResult DeleteNginxManagedFile(string? path)
        {
            var canonical = ValidateNginxManagedFile(path);
            if (!File.Exists(canonical)) throw new FileNotFoundException();
            File.Delete(canonical);
            return new PrivilegedOperationResult(true);
        }

        /// <summary>Grants the configured Nginx worker read access and the Server ancestor traversal
        /// for an explicitly selected public directory. It never changes ownership or grants write access.</summary>
        static async Task<PrivilegedOperationResult> GrantNginxStaticSiteReadAccessAsync(string? path)
        {
            if (!OperatingSystem.IsLinux())
                return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Nginx static-site ACL support is unavailable");
            if (!File.Exists("/usr/bin/setfacl"))
                return Fail(64, PrivilegedProblemCode.DependencyMissing, "Nginx static-site ACL support requires the acl package");
            var directory = ValidateNginxStaticSiteDirectory(path);
            var worker = ResolveNginxWorkerUser();
            if (worker is null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Nginx worker account could not be determined");
            var service = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl",
                ["show", "relaxkonos-server.service", "--property=User", "--value"], "Server account could not be determined");
            if (!service.Success) return service;
            var serverUser = DecodeUtf8(service.OutputBase64)?.Trim();
            if (string.IsNullOrEmpty(serverUser)) serverUser = "root";
            if (!System.Text.RegularExpressions.Regex.IsMatch(serverUser, @"\A[a-z_][a-z0-9_-]{0,31}\z")
                || !File.ReadLines("/etc/passwd").Any(line => line.StartsWith(serverUser + ":", StringComparison.Ordinal)))
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "Server account could not be determined");

            // An execute-only ACL on ancestors permits traversal without making their contents listable.
            var ancestor = Directory.GetParent(directory)?.FullName;
            while (!string.IsNullOrEmpty(ancestor) && ancestor != "/")
            {
                var traversalAcl = serverUser == "root" || serverUser == worker
                    ? $"u:{worker}:--x" : $"u:{worker}:--x,u:{serverUser}:--x";
                var traversable = await RunFixedCommandAsync("/usr/bin/setfacl", ["-m", traversalAcl, ancestor],
                    TimeSpan.FromSeconds(30), "could not grant Nginx directory traversal");
                if (!traversable.Success) return traversable;
                ancestor = Directory.GetParent(ancestor)?.FullName;
            }

            // X grants execute to directories, and only to regular files that were already executable.
            // Default ACLs keep new content readable without widening it to all local accounts.
            var readable = await RunFixedCommandAsync("/usr/bin/setfacl", ["-P", "-R", "-m", $"u:{worker}:rX", directory],
                TimeSpan.FromMinutes(2), "could not grant Nginx read access");
            if (!readable.Success) return readable;
            var directories = new[] { directory }.Concat(Directory.EnumerateDirectories(directory, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            })).Take(10_001).ToArray();
            if (directories.Length > 10_000) return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "static-site directory tree is too large for ACL grant");
            foreach (var childDirectory in directories)
            {
                var defaults = await RunFixedCommandAsync("/usr/bin/setfacl", ["-m", $"d:u:{worker}:rx", childDirectory],
                    TimeSpan.FromSeconds(30), "could not set default Nginx read access");
                if (!defaults.Success) return defaults;
            }
            return new PrivilegedOperationResult(true);
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static PrivilegedOperationResult GrantWindowsNginxStaticSiteReadAccess(string? path, WindowsManagedRuntimePolicy? policy)
        {
            if (policy is null) return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "Windows Nginx runtime policy is unavailable");
            WindowsNginxStaticSiteAccess.Grant(path, policy);
            return new PrivilegedOperationResult(true);
        }

        static string ValidateNginxStaticSiteDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new UnauthorizedAccessException();
            var canonical = Path.GetFullPath(path);
            if (canonical == "/" || IsWithin(canonical, "/etc") || IsWithin(canonical, "/proc") || IsWithin(canonical, "/sys")
                || IsWithin(canonical, "/dev") || IsWithin(canonical, "/run") || IsWithin(canonical, "/root")
                || !Directory.Exists(canonical)) throw new UnauthorizedAccessException();
            EnsureNoReparsePoints("/", canonical);
            return canonical;
        }

        static string? ResolveNginxWorkerUser()
        {
            const string configuration = "/etc/nginx/nginx.conf";
            if (!File.Exists(configuration)) return null;
            var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(configuration),
                @"^\s*user\s+(?<user>[a-z_][a-z0-9_-]{0,31})(?:\s+[a-z_][a-z0-9_-]{0,31})?\s*;",
                System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (!match.Success) return null;
            var user = match.Groups["user"].Value;
            return File.ReadLines("/etc/passwd").Any(line => line.StartsWith(user + ":", StringComparison.Ordinal)) ? user : null;
        }

        static string ValidateNginxManagedFile(string? path)
        {
            if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new UnauthorizedAccessException();
            var canonical = Path.GetFullPath(path);
            const string includeRoot = "/etc/nginx/conf.d";
            var relaxkonosDirectory = Path.Combine(includeRoot, "relaxkonos.d");
            const string staticSitesRoot = "/var/lib/relaxkonos/webserver/nginx/sites";
            var allowed = string.Equals(canonical, Path.Combine(includeRoot, "relaxkonos.conf"), StringComparison.Ordinal)
                          || IsWithin(canonical, relaxkonosDirectory)
                          || Path.GetFileName(canonical).StartsWith("relaxkonos.", StringComparison.Ordinal) && IsWithin(canonical, includeRoot)
                          || IsWithin(canonical, staticSitesRoot);
            var extensionAllowed = IsWithin(canonical, staticSitesRoot)
                ? Path.GetExtension(canonical) is ".html" or ".stage" or ".rollback"
                : Path.GetExtension(canonical) is ".conf" or ".json" or ".stage" or ".rollback"
                  || string.Equals(canonical, Path.Combine(relaxkonosDirectory, "acme-http01.enabled"), StringComparison.Ordinal);
            if (!allowed || !extensionAllowed)
                throw new UnauthorizedAccessException();
            EnsureNoReparsePoints(IsWithin(canonical, staticSitesRoot) ? staticSitesRoot : includeRoot, canonical);
            return canonical;
        }

        static async Task<PrivilegedOperationResult> InstallGitPackageAsync()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/apt-get")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "git package operation is unavailable");
            var update = await RunAptAsync( ["update"], TimeSpan.FromMinutes(10), "git package update failed");
            return update.Success
                ? await RunAptAsync( ["install", "--yes", "--no-install-recommends", "git"], TimeSpan.FromMinutes(10), "git package install failed")
                : update;
        }

        static Task<PrivilegedOperationResult> ReadFirewallStatusAsync(bool numbered)
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/ufw"))
                return Task.FromResult(Fail(64, PrivilegedProblemCode.UnsupportedOperation, "ufw is unavailable"));
            return RunFixedCommandWithOutputAsync("/usr/sbin/ufw", numbered ? ["status", "numbered"] : ["status", "verbose"], "firewall status failed");
        }

        static Task<PrivilegedOperationResult> SetFirewallEnabledAsync(bool? enabled) => enabled is null
            ? Task.FromResult(Fail(64, PrivilegedProblemCode.InvalidRequest, "firewall enabled state is required"))
            : RunUfwAsync(["--force", enabled.Value ? "enable" : "disable"], "firewall state update failed");

        static Task<PrivilegedOperationResult> SetFirewallDefaultsAsync(FirewallDefaultPolicy? incoming, FirewallDefaultPolicy? outgoing)
        {
            if (incoming is null || outgoing is null) return Task.FromResult(Fail(64, PrivilegedProblemCode.InvalidRequest, "firewall defaults are required"));
            return SetFirewallDefaultsCoreAsync(incoming.Value, outgoing.Value);
        }

        static async Task<PrivilegedOperationResult> SetFirewallDefaultsCoreAsync(FirewallDefaultPolicy incoming, FirewallDefaultPolicy outgoing)
        {
            var first = await RunUfwAsync(["default", FirewallPolicy(incoming), "incoming"], "firewall default update failed");
            return first.Success ? await RunUfwAsync(["default", FirewallPolicy(outgoing), "outgoing"], "firewall default update failed") : first;
        }

        static Task<PrivilegedOperationResult> CreateFirewallRuleAsync(PrivilegedOperationRequest request)
            => TryFirewallRuleArguments(request, out var arguments)
                ? RunUfwAsync(arguments, "firewall rule creation failed")
                : Task.FromResult(Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid firewall rule"));

        static async Task<PrivilegedOperationResult> ReplaceFirewallRuleAsync(PrivilegedOperationRequest request)
        {
            if (!TryFirewallRuleNumber(request.FirewallRuleNumber, out var number) || !TryFirewallRuleArguments(request, out var rule))
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid firewall rule replacement");
            if (request.FirewallCompanionRuleNumber is { } companion && (!TryFirewallRuleNumber(companion, out _) || companion == number))
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid firewall companion rule");
            var delete = await DeleteFirewallRuleAsync(number, request.FirewallCompanionRuleNumber);
            return delete.Success ? await RunUfwAsync(["insert", number.ToString(System.Globalization.CultureInfo.InvariantCulture), .. rule], "firewall rule replacement failed") : delete;
        }

        static async Task<PrivilegedOperationResult> DeleteFirewallRuleAsync(int? requestedNumber, int? requestedCompanion)
        {
            if (!TryFirewallRuleNumber(requestedNumber, out var number)) return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid firewall rule number");
            if (requestedCompanion is { } companion && (!TryFirewallRuleNumber(companion, out _) || companion == number))
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid firewall companion rule");
            var numbers = requestedCompanion is { } value ? new[] { number, value }.OrderDescending().ToArray() : [number];
            foreach (var item in numbers)
            {
                var deleted = await RunUfwAsync(["--force", "delete", item.ToString(System.Globalization.CultureInfo.InvariantCulture)], "firewall rule deletion failed");
                if (!deleted.Success) return deleted;
            }
            return new PrivilegedOperationResult(true);
        }

        static bool TryFirewallRuleArguments(PrivilegedOperationRequest request, out string[] arguments)
        {
            arguments = [];
            if (request.FirewallRuleAction is null || request.FirewallRuleDirection is null || request.FirewallRuleProtocol is null
                || !TryFirewallEndpoint(request.FirewallSource, out var source) || !TryFirewallEndpoint(request.FirewallDestination, out var destination)
                || !TryFirewallPort(request.FirewallPort, out var port)) return false;
            arguments = [FirewallAction(request.FirewallRuleAction.Value), FirewallDirection(request.FirewallRuleDirection.Value)];
            if (request.FirewallRuleProtocol != FirewallRuleProtocol.Any) arguments = [.. arguments, "proto", FirewallProtocol(request.FirewallRuleProtocol.Value)];
            arguments = [.. arguments, "from", source, "to", destination];
            if (port == "any") return true;
            arguments = [.. arguments, "port", port];
            return true;
        }

        static bool TryFirewallRuleNumber(int? value, out int number) => (number = value ?? 0) is > 0 and <= 10_000;
        static bool TryFirewallEndpoint(string? value, out string endpoint)
        {
            endpoint = value?.Trim().ToLowerInvariant() ?? string.Empty;
            if (endpoint == "any") return true;
            return endpoint.Length <= 64 && System.Text.RegularExpressions.Regex.IsMatch(endpoint, "^[0-9a-f:.]+(/[0-9]{1,3})?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        static bool TryFirewallPort(string? value, out string port)
        {
            port = value?.Trim().ToLowerInvariant() ?? string.Empty;
            if (port == "any") return true;
            if (!System.Text.RegularExpressions.Regex.IsMatch(port, "^[0-9]+(:[0-9]+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return false;
            var parts = port.Split(':');
            return int.TryParse(parts[0], out var first) && first is >= 1 and <= 65535
                                                         && int.TryParse(parts[^1], out var last) && last >= first && last <= 65535;
        }
        static string FirewallAction(FirewallRuleAction value) => value.ToString().ToLowerInvariant();
        static string FirewallDirection(FirewallRuleDirection value) => value.ToString().ToLowerInvariant();
        static string FirewallProtocol(FirewallRuleProtocol value) => value.ToString().ToLowerInvariant();
        static string FirewallPolicy(FirewallDefaultPolicy value) => value.ToString().ToLowerInvariant();

// SMB is a deliberately self-contained, fixed-resource Helper surface. None of these methods
// accepts executable names, service names, package names, config paths, or Samba directives.
        const string SmbMainConfiguration = "/etc/samba/smb.conf";
        const string SmbManagedConfiguration = "/etc/samba/relaxkonos.conf";

        static async Task<PrivilegedOperationResult> DetectSmbAsync()
        {
            if (!OperatingSystem.IsLinux()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "SMB detection is unavailable on this platform");
            if (!IsSupportedDebianFamily()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Linux distribution is unsupported");
            if (!File.Exists("/usr/sbin/smbd")) return SmbOutput(new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.NotInstalled, null, false, false, "file-services.smb.not_installed"));
            var version = await RunFixedCommandWithOutputAsync("/usr/sbin/smbd", ["--version"], "Samba version check failed");
            var active = await RunFixedCommandAsync("/usr/bin/systemctl", ["is-active", "--quiet", "smbd.service"], TimeSpan.FromSeconds(10), "Samba service is inactive");
            var port = IsTcpPortListening(445);
            var state = active.Success ? (port ? FileServiceRuntimeState.Running : FileServiceRuntimeState.Failed) : FileServiceRuntimeState.Stopped;
            return SmbOutput(new FileServiceStatusDto(FileServiceProtocol.Smb, state, DecodeUtf8(version.OutputBase64)?.Trim(), active.Success, port,
                state == FileServiceRuntimeState.Running ? null : port ? "file-services.smb.service_stopped" : "file-services.smb.port_unavailable"));
        }

        static async Task<PrivilegedOperationResult> InstallSambaPackageAsync()
        {
            if (!OperatingSystem.IsLinux() || !IsSupportedDebianFamily() || !File.Exists("/usr/bin/apt-get"))
                return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba installation is unavailable on this platform");
            var update = await RunAptAsync( ["update"], TimeSpan.FromMinutes(10), "Samba package update failed");
            return update.Success ? await RunAptAsync( ["install", "--yes", "--no-install-recommends", "samba"], TimeSpan.FromMinutes(10), "Samba package install failed") : update;
        }

        static async Task<PrivilegedOperationResult> ApplySmbServiceActionAsync(SmbServiceAction? action)
        {
            if (!OperatingSystem.IsLinux() || action is null || !File.Exists("/usr/bin/systemctl")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba service operation is unavailable");
            var verb = action.Value switch { SmbServiceAction.Start => "start", SmbServiceAction.Stop => "stop", SmbServiceAction.Restart => "restart", SmbServiceAction.Reload => "reload", _ => throw new ArgumentOutOfRangeException(nameof(action)) };
            var result = await RunFixedCommandAsync("/usr/bin/systemctl", [verb, "smbd.service"], TimeSpan.FromSeconds(30), "Samba service operation failed");
            if (!result.Success || action == SmbServiceAction.Stop) return result;
            if (!await IsSmbHealthyAsync())
                return Fail(1, PrivilegedProblemCode.InternalError, IsTcpPortListening(445) ? "Samba service health check failed" : "Samba port unavailable after service action");
            return result;
        }

        static async Task<PrivilegedOperationResult> ReadSmbManagedConfigurationAsync()
        {
            if (!OperatingSystem.IsLinux()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba configuration is unavailable");
            if (!File.Exists(SmbManagedConfiguration)) return SmbOutput<IReadOnlyList<FileShareDto>>([]);
            try { return SmbOutput<IReadOnlyList<FileShareDto>>(ParseManagedShares(await File.ReadAllLinesAsync(SmbManagedConfiguration))); }
            catch (InvalidDataException) { return Fail(64, PrivilegedProblemCode.Conflict, "Samba managed configuration is externally modified"); }
        }

        static async Task<PrivilegedOperationResult> ReadSambaUsersAsync()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/etc/passwd")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba users are unavailable");
            var enabled = new HashSet<string>(StringComparer.Ordinal);
            if (File.Exists("/usr/bin/pdbedit"))
            {
                var result = await RunFixedCommandWithOutputAsync("/usr/bin/pdbedit", ["-L", "-v"], "Samba user enumeration failed");
                if (result.Success && DecodeUtf8(result.OutputBase64) is { } output)
                    enabled.UnionWith(SambaUserStatus.ParseEnabledUsers(output).Where(IsValidSmbUsername));
            }
            var users = File.ReadLines("/etc/passwd").Select(line => line.Split(':')).Where(parts => parts.Length >= 7 && IsValidSmbUsername(parts[0]) && int.TryParse(parts[2], out var uid) && uid >= 1000 && !parts[6].Contains("nologin", StringComparison.OrdinalIgnoreCase))
                .Select(parts => new FileServiceUserDto(parts[0], enabled.Contains(parts[0]), true)).OrderBy(x => x.Username, StringComparer.Ordinal).ToArray();
            return SmbOutput<IReadOnlyList<FileServiceUserDto>>(users);
        }

        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        static async Task<SambaServiceEntry> ReadSambaEntryAsync()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { return await SambaServiceEntry.ReadAsync(deadline.Token); }
            catch (Exception e) when (e is OperationCanceledException or System.ComponentModel.Win32Exception
                or DecoderFallbackException) { throw new InvalidDataException("Samba entry unavailable.", e); }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        static async Task<bool> ValidateSambaCandidateAsync(SambaServiceEntry entry, SambaManagedFile main,
            byte[] candidate, string staging) =>
            entry == await ReadSambaEntryAsync() &&
            await main.ValidateAsync(entry, candidate, staging, async path => (await RunFixedCommandAsync("/usr/bin/testparm",
                ["--suppress-prompt", path], TimeSpan.FromSeconds(30), "Samba candidate validation failed")).Success) &&
            entry == await ReadSambaEntryAsync();

        static async Task<PrivilegedOperationResult> ChangeLinuxShareAsync(PrivilegedOperationRequest request)
        {
            if (!OperatingSystem.IsLinux() || !IsSupportedDebianFamily() || !File.Exists("/usr/bin/testparm") || !File.Exists("/usr/bin/systemctl"))
                return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba configuration is unavailable");
            if (request.OperationId is not { } operation || operation == Guid.Empty ||
                request.SmbLinuxChange is not { } change || !change.IsValid() ||
                request != new PrivilegedOperationRequest(request.Operation, OperationId: operation, SmbLinuxChange: change,
                    Version: request.Version, Correlation: request.Correlation))
                return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid Samba share request");
            await SambaManagedFile.Gate.WaitAsync();
            try
            {
                var entry = await ReadSambaEntryAsync();
                if (entry.Configuration != SmbMainConfiguration)
                    return Fail(64, PrivilegedProblemCode.Conflict, "Samba service entry differs");
                var main = await SambaManagedFile.ReadAsync(SmbMainConfiguration);
                var original = await SambaManagedFile.ReadAsync(SmbManagedConfiguration);
                SambaMainConfiguration.Inspect(entry, main.Bytes, original.Bytes);
                var candidate = System.Text.Encoding.UTF8.GetBytes(SambaShareConfiguration.Change(original.Bytes, change, IsValidSmbShare));
                var written = await original.ReplaceAsync(main, candidate, path => ValidateSambaCandidateAsync(entry, main, candidate, path));
                var tested = await RunFixedCommandAsync("/usr/bin/testparm", ["--suppress-prompt", SmbMainConfiguration], TimeSpan.FromSeconds(30), "Samba configuration validation failed");
                if (!tested.Success) return await RestoreSmbConfigurationAsync(entry, main, original, written, "Samba configuration validation failed");
                var verified = await VerifySambaPublicationAsync(entry, main, written);
                if (verified == SambaMainConfiguration.Publication.Changed)
                    return Fail(64, PrivilegedProblemCode.Conflict, "Samba configuration changed during publication");
                if (verified == SambaMainConfiguration.Publication.Failed)
                    return await RestoreSmbConfigurationAsync(entry, main, original, written, "Samba reload or health check failed");
                return SmbOutput(new SmbLinuxWriteReceipt(operation, verified == SambaMainConfiguration.Publication.ConfigurationOnly));
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return Fail(64, PrivilegedProblemCode.Conflict, "Samba configuration requires reconciliation");
            }
            finally { SambaManagedFile.Gate.Release(); }
        }

        static async Task<PrivilegedOperationResult> SetSambaUserEnabledAsync(string? username, bool? enabled)
        {
            if (!OperatingSystem.IsLinux() || !IsValidSmbUsername(username) || enabled is null || !UserExists(username!)) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Samba system account is invalid");
            if (!File.Exists("/usr/bin/smbpasswd")) return Fail(2, PrivilegedProblemCode.NotFound, "Samba is not installed");
            return await RunFixedCommandAsync("/usr/bin/smbpasswd", [enabled.Value ? "-e" : "-d", username!], TimeSpan.FromSeconds(30), "Samba credential update failed", "smbpasswd-account-state");
        }

        static async Task<PrivilegedOperationResult> SetSambaUserPasswordAsync(string? username, string? password)
        {
            if (!OperatingSystem.IsLinux() || !IsValidSmbUsername(username) || !UserExists(username!) || password is not { Length: >= 12 and <= 1024 } || password.Any(char.IsControl)) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Samba credential request is invalid");
            if (!File.Exists("/usr/bin/smbpasswd")) return Fail(2, PrivilegedProblemCode.NotFound, "Samba is not installed");
            // smbpasswd's documented noninteractive stdin protocol is fixed here; the secret is not logged or returned.
            using var process = new System.Diagnostics.Process { StartInfo = new System.Diagnostics.ProcessStartInfo("/usr/bin/smbpasswd") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true } };
            foreach (var argument in SambaCredentialCommand.SetPassword(username!)) process.StartInfo.ArgumentList.Add(argument);
            if (!process.Start()) return Fail(69, PrivilegedProblemCode.HelperUnavailable, "Samba credential helper could not start");
            await process.StandardInput.WriteLineAsync(password); await process.StandardInput.WriteLineAsync(password); await process.StandardInput.DisposeAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); } catch (OperationCanceledException) { return Fail(124, PrivilegedProblemCode.TimedOut, "Samba credential operation timed out"); }
            await error;
            if (process.ExitCode == 0) return new PrivilegedOperationResult(true);
            WriteHelperDiagnostic("smbpasswd-password", process.ExitCode);
            return Fail(1, PrivilegedProblemCode.InternalError, "Samba credential update failed");
        }

        static async Task<bool> IsSmbHealthyAsync()
        {
            var active = await RunFixedCommandAsync("/usr/bin/systemctl", ["is-active", "--quiet", "smbd.service"], TimeSpan.FromSeconds(10), "Samba service inactive");
            var test = await RunFixedCommandAsync("/usr/bin/testparm", ["--suppress-prompt", SmbMainConfiguration], TimeSpan.FromSeconds(30), "Samba configuration invalid");
            return active.Success && test.Success && IsTcpPortListening(445);
        }

        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        static Task<SambaMainConfiguration.Publication> VerifySambaPublicationAsync(SambaServiceEntry entry,
            SambaManagedFile main, SambaManagedFile written) => SambaMainConfiguration.VerifyAsync(entry,
                async () => entry == await ReadSambaEntryAsync() && await main.MatchesAsync() && await written.MatchesAsync(),
                async () => (await ApplySmbServiceActionAsync(SmbServiceAction.Reload)).Success, IsSmbHealthyAsync);

        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        static async Task<PrivilegedOperationResult> RestoreSmbConfigurationAsync(SambaServiceEntry entry, SambaManagedFile main, SambaManagedFile original, SambaManagedFile written, string reason)
        {
            try
            {
                var restored = await written.ReplaceAsync(main, original.Bytes, path => ValidateSambaCandidateAsync(entry, main, original.Bytes, path));
                if (!await main.MatchesAsync() || !await restored.MatchesAsync())
                    return Fail(1, PrivilegedProblemCode.Conflict, "Samba configuration changed during recovery");
                var tested = await RunFixedCommandAsync("/usr/bin/testparm", ["--suppress-prompt", SmbMainConfiguration], TimeSpan.FromSeconds(30), "Samba rollback validation failed");
                if (!tested.Success) return Fail(1, PrivilegedProblemCode.InternalError, "Samba rollback validation failed");
                var verified = await VerifySambaPublicationAsync(entry, main, restored);
                return verified is SambaMainConfiguration.Publication.Reloaded or SambaMainConfiguration.Publication.ConfigurationOnly
                    ? Fail(1, PrivilegedProblemCode.Conflict, reason)
                    : Fail(1, PrivilegedProblemCode.InternalError, "Samba rollback failed");
            }
            catch { return Fail(1, PrivilegedProblemCode.InternalError, "Samba rollback failed"); }
        }

        static IReadOnlyList<FileShareDto> ParseManagedShares(string[] lines) => SambaShareConfiguration.Parse(lines, IsValidSmbShare);

        static bool IsValidSmbShare(SmbManagedShareRequest share) => share.Id.Length is > 0 and <= 64 && System.Text.RegularExpressions.Regex.IsMatch(share.Id, "^[A-Za-z0-9-]+$")
            && System.Text.RegularExpressions.Regex.IsMatch(share.Name, "^[\\p{L}\\p{N}][\\p{L}\\p{N}\\p{M}._ -]{0,79}$") && Path.IsPathFullyQualified(share.Path)
            && Directory.Exists(share.Path) && !HasSmbReparsePoint(share.Path)
            && !HasUnsafeSmbText(share.Name) && !HasUnsafeSmbText(share.Path) && !HasUnsafeSmbText(share.Description)
            && (!share.GuestAllowed || share.Permissions.All(x => x.Access != "ReadWrite" || (IsValidSmbUsername(x.Principal) && x.Principal != "nobody")))
            && share.Permissions.All(x => System.Text.RegularExpressions.Regex.IsMatch(x.Principal, "^[A-Za-z0-9._@\\\\-]{1,256}$") && x.Access is "Read" or "ReadWrite");
        static bool HasUnsafeSmbText(string? value) => value is not null && (value.Any(char.IsControl) || value.Contains('=') || value.Contains('[') || value.Contains(']') || value.StartsWith('-'));
        static bool IsValidSmbUsername(string? username) => username is not null && System.Text.RegularExpressions.Regex.IsMatch(username, "^[a-z_][a-z0-9_-]{0,63}$");
        static bool UserExists(string username) => File.ReadLines("/etc/passwd").Any(line => line.StartsWith(username + ":", StringComparison.Ordinal));
        static bool HasSmbReparsePoint(string path)
        {
            for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
                if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
            return false;
        }
        static bool IsSupportedDebianFamily() => LinuxDistributionSupport.IsSambaSupported();
        static bool IsTcpPortListening(int port) => System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);
        static string? DecodeUtf8(string? output) { try { return output is null ? null : System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(output)); } catch (FormatException) { return null; } }
        static PrivilegedOperationResult SmbOutput<T>(T value) => new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)));
        static async Task AtomicWriteTextAsync(string path, string content) => await AtomicWriteBytesAsync(path, new System.Text.UTF8Encoding(false).GetBytes(content));
        static async Task AtomicWriteBytesAsync(string path, byte[] bytes) { var temp = path + ".relaxkonos-" + Guid.NewGuid().ToString("N"); await File.WriteAllBytesAsync(temp, bytes); File.Move(temp, path, overwrite: true); }
    }

    /// <summary>Host-supplied allowlists for the closed-set privileged operation dispatcher.</summary>
    public sealed record PrivilegedOperationPolicy(IReadOnlyList<string> ManualFileRoots,
        IReadOnlyList<string> AdministratorFileRoots, IReadOnlyList<string> RootFileRoots,
        IReadOnlyList<string> AllowedServiceIds, RelaxKonOS.PrivilegedHelper.WindowsManagedRuntimePolicy? WindowsRuntimes = null)
    {
        public IReadOnlyList<string> FileRoots(PrivilegedFileAuthorizationSource source) => source switch
        {
            PrivilegedFileAuthorizationSource.ManualGrant => ManualFileRoots,
            PrivilegedFileAuthorizationSource.HostAdministrator => AdministratorFileRoots,
            PrivilegedFileAuthorizationSource.HostRoot => RootFileRoots,
            _ => [],
        };
    }
}
