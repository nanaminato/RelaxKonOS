using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule;

namespace RelaxKonOS.Server.Docker;

// No YAML or environment bytes are linked into the filesystem, even during
// staging. Each invocation takes its own read-only copies of the handles.
internal sealed class LinuxComposeInputs : IDisposable
{
    private readonly List<SafeFileHandle> inputs = [];

    internal string Stage(ReadOnlySpan<byte> bytes)
    {
        const int closeOnExec = 1, allowSealing = 2, ownerRead = 0x100;
        const int addSeals = 1033, getSeals = 1034, immutable = 1 | 2 | 4 | 8; // seal, shrink, grow, write
        var fd = memfd_create("rk-compose-input", closeOnExec | allowSealing);
        if (fd < 0) throw Invalid();
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        inputs.Add(handle);
        if (fchmod(handle, ownerRead) != 0) throw Invalid();
        RandomAccess.Write(handle, bytes, 0);
        if (fcntl(handle, addSeals, immutable) != 0) throw Invalid();
        var seals = fcntl(handle, getSeals, 0);
        if (seals < 0 || (seals & immutable) != immutable) throw Invalid();
        return FormattableString.Invariant($"/proc/{Environment.ProcessId}/fd/{fd}");
    }

    // Reopen the exact parent handles before signalling readiness. After
    // admission, Compose can reopen its own descriptors through /proc even
    // if Core exits. A missing parent or a failed open cannot dispatch.
    private const string Prepare = """
        args=()
        while (( $# )); do
            case "$1" in
                --file|--env-file)
                    [[ "$2" == /proc/"$PPID"/fd/* ]] || exit 1
                    exec {input}<"$2" || exit 1
                    args+=("$1" "/proc/$$/fd/$input")
                    shift 2 ;;
                *) args+=("$1"); shift ;;
            esac
        done
        printf R && IFS= read -r go && [[ "$go" == go ]] && exec /usr/bin/env -i "${args[@]}"
        """;

    internal static ProcessStartInfo Launch(ProcessStartInfo staged, bool writing)
    {
        // Preserve the unmodified argument list for the independent ps. Drop
        // even shell-created variables before starting the pinned executable.
        var launch = new ProcessStartInfo("/bin/bash")
        {
            WorkingDirectory = staged.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        launch.Environment.Clear();
        if (writing) LinuxDockerCommand.PrependLock(launch, LinuxEngineLease.NativeDirectory);
        foreach (var argument in new[] { "--noprofile", "--norc", "-c", Prepare.ReplaceLineEndings("\n"), "compose-inputs" })
            launch.ArgumentList.Add(argument);
        foreach (var key in new[] { "HOME", "USERPROFILE", "DOCKER_CONFIG", "TEMP", "TMP", "TMPDIR",
            "DOCKER_HOST", "COMPOSE_DISABLE_ENV_FILE" })
            launch.ArgumentList.Add(key + "=" + staged.Environment[key]);
        launch.ArgumentList.Add(staged.FileName);
        foreach (var argument in staged.ArgumentList) launch.ArgumentList.Add(argument);
        return launch;
    }

    public void Dispose()
    {
        foreach (var handle in inputs) handle.Dispose();
    }

    private static DockerReadException Invalid() => new("docker.render_unverified");
    [DllImport("libc")] private static extern int memfd_create(string name, int flags);
    [DllImport("libc")] private static extern int fchmod(SafeFileHandle fd, int mode);
    [DllImport("libc")] private static extern int fcntl(SafeFileHandle fd, int command, int flags);
}
