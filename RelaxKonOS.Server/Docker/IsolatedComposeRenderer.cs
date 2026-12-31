using System.ComponentModel;
using System.Text;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

// Standalone Compose executable from a trusted, immutable local installation. Never search PATH.
internal sealed class IsolatedComposeRenderer(string executable, string expectedSha256, TimeSpan? timeout = null) : IComposePreviewRenderer, IComposePublisher
{
    public Task<ComposeRenderResult> RenderAsync(string project, IReadOnlyList<ComposeSourceInput> inputs,
        IReadOnlyList<string> profiles, CancellationToken ct) =>
        StageAsync(project, inputs, profiles, (start, digest) =>
        {
            start.ArgumentList.Add("config");
            start.ArgumentList.Add("--format");
            start.ArgumentList.Add("json");
            return ExecuteAsync(start, digest, ct);
        }, ct);

    public Task<IReadOnlyList<string>> PublishAsync(DockerReadGrant grant, VerifiedComposeCandidate candidate,
        Func<CancellationToken, Task> beforeLaunch, CancellationToken ct) =>
        StageAsync(candidate.Project, candidate.Source.Inputs, candidate.Source.Profiles, async (start, digest) =>
        {
            if (digest != candidate.ToolDigest) throw Invalid();
            // Same closed local endpoint policy as inventory. Opening a reader does not connect.
            using var endpoint = LocalDockerInventoryReader.Open(grant.Endpoint);
            start.Environment["DOCKER_HOST"] = grant.Endpoint;
            using var admission = LocalEngineWrites.TryChange() ?? throw new DockerReadException("docker.engine_busy");
            return await UpAndListAsync(start, beforeLaunch,
                async (info, up, token) => (await ExecuteAsync(info, digest, token, up)).Json, ct);
        }, ct);

    internal static async Task<IReadOnlyList<string>> UpAndListAsync(ProcessStartInfo start,
        Func<CancellationToken, Task> beforeLaunch,
        Func<ProcessStartInfo, bool, CancellationToken, Task<ReadOnlyMemory<byte>>> run, CancellationToken ct)
    {
        var prefix = start.ArgumentList.Count;
        foreach (var argument in new[] { "up", "--detach", "--no-build", "--pull", "never", "--wait", "--wait-timeout", "120" })
            start.ArgumentList.Add(argument);
        await beforeLaunch(ct);
        ct.ThrowIfCancellationRequested();
        await run(start, true, ct);
        ct.ThrowIfCancellationRequested();
        while (start.ArgumentList.Count > prefix) start.ArgumentList.RemoveAt(prefix);
        foreach (var argument in new[] { "ps", "--all", "--quiet", "--no-trunc", "--orphans=true" })
            start.ArgumentList.Add(argument);
        var output = await run(start, false, ct);
        var ids = Encoding.ASCII.GetString(output.Span).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (ids.Length is 0 or > 4096 || ids.Any(id => id.Length != 64 || !id.All(char.IsAsciiHexDigitLower)) ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) throw Invalid();
        return ids;
    }

    private async Task<T> StageAsync<T>(string project, IReadOnlyList<ComposeSourceInput> inputs,
        IReadOnlyList<string> profiles, Func<ProcessStartInfo, string, Task<T>> execute, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(executable) || expectedSha256 is not { Length: 64 } ||
            !expectedSha256.All(char.IsAsciiHexDigit)) throw new DockerReadException("docker.renderer_unavailable");
        if (timeout is { } budget && (budget <= TimeSpan.Zero || budget > TimeSpan.FromSeconds(20))) throw Invalid();
        if (!DockerStackValidation.IsValidProjectName(project) || DockerStackValidation.IsApplicationResourceName(project) ||
            !Path.IsPathFullyQualified(executable) || inputs.Count is 0 or > 32 ||
            inputs.Sum(i => (long)i.Bytes.Length) > 1024 * 1024) throw Invalid();
        var frozen = inputs.Select(i => i with { Bytes = i.Bytes.ToArray() }).ToArray();
        var selected = profiles.ToArray();
        if (!ComposeInputInspection.Inspect(new("", selected, frozen, ""), ct).CanRender) throw Invalid();
        using var binary = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(binary, ct));
        if (!string.Equals(digest, expectedSha256, StringComparison.OrdinalIgnoreCase)) throw Invalid();

        var directory = CreateWorkspace();
        var staged = new List<(string Path, string Stamp)>();
        var reader = new PinnedDirectoryReader([directory]);
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment.Clear();
            if (OperatingSystem.IsWindows()) start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var key in new[] { "HOME", "USERPROFILE", "DOCKER_CONFIG", "TEMP", "TMP", "TMPDIR" })
                start.Environment[key] = directory;
            start.Environment["DOCKER_HOST"] = OperatingSystem.IsWindows()
                ? "npipe:////./pipe/unused-" + Guid.NewGuid().ToString("N")
                : "unix://" + Path.Combine(directory, "unused.sock");
            start.Environment["COMPOSE_DISABLE_ENV_FILE"] = "1";

            void Option(string name, string value)
            {
                start.ArgumentList.Add(name);
                start.ArgumentList.Add(value);
            }

            Option("--project-name", project);
            Option("--project-directory", directory);
            foreach (var profile in selected) Option("--profile", profile);
            foreach (var input in frozen)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(directory, $"input-{staged.Count}" + (input.Environment ? ".env" : ".yaml"));
                var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                try
                {
                    await using (file) await file.WriteAsync(input.Bytes, ct);
                }
                finally
                {
                    // Include partially written files in cleanup even when the caller cancels.
                    staged.Add((path, reader.Identify(path)));
                }
                Option(input.Environment ? "--env-file" : "--file", path);
            }
            return await execute(start, digest);
        }
        finally
        {
            try
            {
                foreach (var (path, stamp) in staged)
                {
                    if (reader.Identify(path) != stamp) throw Invalid();
                    File.Delete(path);
                }
                reader.IdentifyDirectory(directory);
                Directory.Delete(directory, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DockerReadException)
            {
                throw new DockerReadException("docker.render_cleanup_required");
            }
        }
    }

    private static string CreateWorkspace()
    {
        if (!OperatingSystem.IsWindows())
            return Directory.CreateTempSubdirectory("rk-compose-").FullName;

        var path = Path.Combine(Path.GetTempPath(), "rk-compose-" + Guid.NewGuid().ToString("N"));
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User ?? throw Invalid(), FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(acl);
        return path;
    }

    private static ProcessStartInfo GuardPublish(ProcessStartInfo staged)
    {
        // Keep the original start information intact for the independent ps.
        // The handshake shell can add PWD, SHLVL and other implicit inputs.
        // Recreate only the fixed, non-secret render environment after it.
        var launch = new ProcessStartInfo("/usr/bin/env")
        {
            WorkingDirectory = staged.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        launch.Environment.Clear();
        LinuxDockerCommand.Configure(launch, LinuxEngineLease.NativeDirectory);
        launch.ArgumentList.Add("-i");
        foreach (var key in new[] { "HOME", "USERPROFILE", "DOCKER_CONFIG", "TEMP", "TMP", "TMPDIR",
            "DOCKER_HOST", "COMPOSE_DISABLE_ENV_FILE" })
            launch.ArgumentList.Add(key + "=" + staged.Environment[key]);
        launch.ArgumentList.Add(staged.FileName);
        foreach (var argument in staged.ArgumentList) launch.ArgumentList.Add(argument);
        return launch;
    }

    private async Task<ComposeRenderResult> ExecuteAsync(ProcessStartInfo start, string digest, CancellationToken ct, bool up = false)
    {
        ct.ThrowIfCancellationRequested();
        var guarded = up && OperatingSystem.IsLinux();
        using var process = new Process { StartInfo = guarded ? GuardPublish(start) : start };
        try { if (!process.Start()) throw Invalid(); }
        catch (Win32Exception) { throw Invalid(); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(up ? TimeSpan.FromSeconds(150) : timeout ?? TimeSpan.FromSeconds(20));
        using var stop = limit.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        try
        {
            if (guarded)
            {
                if (!await LinuxDockerCommand.AdmitAsync(process, limit.Token)) throw Invalid();
            }
            else process.StandardInput.Close();
            var output = DrainAsync(process.StandardOutput.BaseStream, 4194304, limit.Token);
            var error = DrainAsync(process.StandardError.BaseStream, 4096, limit.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(limit.Token));
            limit.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || output.Result is not { } json || !up && json.Length == 0) throw Invalid();
            return new(digest, json, error.Result is not { Length: 0 });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Invalid(); }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static async Task<byte[]?> DrainAsync(Stream stream, int maximum, CancellationToken ct)
    {
        var buffer = new byte[16384];
        using var bytes = new MemoryStream();
        bool overflow = false;
        int count;
        while ((count = await stream.ReadAsync(buffer, ct)) != 0)
        {
            if (bytes.Length + count > maximum) overflow = true;
            if (!overflow) bytes.Write(buffer, 0, count);
        }
        return overflow ? null : bytes.ToArray();
    }

    private static DockerReadException Invalid() => new("docker.render_unverified");
}
