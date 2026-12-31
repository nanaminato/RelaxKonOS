using System.Diagnostics;
using System.Text;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.ServerModule.Git;

internal sealed class GitBuildProcessCleanupException(Exception inner) : Exception("Git build process cleanup requires recovery.", inner);
internal sealed class GitBuildCommandRunner(string? nativeWriteDirectory) : IGitBuildCommandRunner
{
    public async Task<(int ExitCode, List<string> Lines)> RunAsync(string file, IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string> env, TimeSpan timeout, CancellationToken cancellationToken,
        Action<IReadOnlyList<string>>? onOutput = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var process = new Process { StartInfo = new ProcessStartInfo(file) { RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() } };
        var writing = file == "docker" && args is ["--host", _, "buildx", "build", ..] or ["--host", _, "image", "rm", ..];
        if (writing)
        {
            if (nativeWriteDirectory is null) throw new GitBuildProblem("git-build.tool-unavailable", 503);
            LinuxDockerCommand.Configure(process.StartInfo, nativeWriteDirectory);
        }
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        if (file == "docker")
        {
            // The CLI and its Buildx plugin must use the same selected endpoint, including on cancellation.
            foreach (var name in new[] { "DOCKER_CONTEXT", "DOCKER_HOST", "DOCKER_TLS", "DOCKER_TLS_VERIFY",
                "DOCKER_CERT_PATH", "BUILDX_BUILDER", "BUILDKIT_HOST", "BUILDKIT_TLS", "BUILDKIT_TLS_VERIFY" })
                process.StartInfo.Environment.Remove(name);
        }
        foreach (var pair in env) process.StartInfo.Environment[pair.Key] = pair.Value;
        try { if (!process.Start()) throw new GitBuildProblem("git-build.tool-unavailable", 503); }
        catch (System.ComponentModel.Win32Exception) { throw new GitBuildProblem("git-build.tool-unavailable", 503); }
        var lines = new List<string>();
        var pending = new List<string>();
        async Task Drain(StreamReader reader)
        {
            var buffer = new char[4096];
            var current = new StringBuilder(1024);
            void Emit()
            {
                var line = current.ToString();
                current.Clear();
                string[]? batch = null;
                lock (lines)
                {
                    if (lines.Count < 4000) lines.Add(line);
                    if (onOutput is not null)
                    {
                        pending.Add(line);
                        if (pending.Count >= 20) { batch = [.. pending]; pending.Clear(); }
                    }
                }
                if (batch is not null) onOutput!(batch);
            }
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), limit.Token)) != 0)
                for (var index = 0; index < count; index++)
                {
                    if (buffer[index] == '\n') Emit();
                    else if (buffer[index] != '\r' && current.Length < 1024) current.Append(buffer[index]);
                }
            if (current.Length != 0) Emit();
        }
        try
        {
            if (writing && !await LinuxDockerCommand.AdmitAsync(process, limit.Token))
                throw new GitBuildProblem("git-build.tool-unavailable", 503);
            await Task.WhenAll(Drain(process.StandardOutput), Drain(process.StandardError), process.WaitForExitAsync(limit.Token));
            if (pending.Count != 0) onOutput?.Invoke([.. pending]);
        }
        catch
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception cleanup) { throw new GitBuildProcessCleanupException(cleanup); }
            throw;
        }
        return (process.ExitCode, lines);
    }

}
