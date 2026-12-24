using System.Diagnostics;
using System.Security.Cryptography;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Tunnels;

// Windows requires a pinned launch. Linux correlates the retained Server child
// with /proc and a separately trusted digest. Never accept a PID as authority.
internal sealed class FrpcExecutable(string directory) : PinnedDirectoryReader([directory])
{
    private sealed record Proof(int Pid, long Start, string Path, string Configuration, string Stamp, string Digest);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Process, Proof> proofs = new();

    internal async Task<bool> MatchesFileAsync(string path, string digest, CancellationToken ct)
    {
        using var opened = Authorized(path, false);
        using var file = new FileStream(opened.Handle, FileAccess.Read);
        return await MatchesAsync(file, digest, ct) && Identify(path) == opened.Stamp;
    }

    // Caller owns the Process and its lifetime even when post-start checks fail.
    // Hold the opened executable and ancestor handles across launch. Windows
    // denies replacement and writes while pinned. This does not hold on Linux.
    internal async Task<bool> StartVerifiedAsync(Process process, string acceptedDigest, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var info = process.StartInfo;
        var path = info.FileName;
        if (info.ArgumentList is not ["-c", var config] || !Path.IsPathFullyQualified(config) ||
            Path.GetFileName(config) != "frpc.toml" || info.Arguments.Length != 0 ||
            info.UseShellExecute || !Path.IsPathFullyQualified(path) || proofs.TryGetValue(process, out _) ||
            acceptedDigest is not { Length: 64 } || !acceptedDigest.All(char.IsAsciiHexDigitUpper)) return false;
        using var opened = Authorized(path, false);
        using var file = new FileStream(opened.Handle, FileAccess.Read);
        if (!await MatchesAsync(file, acceptedDigest, ct) || Identify(path) != opened.Stamp) return false;
        ct.ThrowIfCancellationRequested();
        if (process.StartInfo != info || info.FileName != path || info.UseShellExecute ||
            info.ArgumentList is not ["-c", var current] || current != config || !process.Start()) return false;
        var proof = new Proof(process.Id, process.StartTime.ToUniversalTime().Ticks, path, config, opened.Stamp, acceptedDigest);
        if (!Current(process, proof, opened) || Identify(path) != proof.Stamp) return false;
        proofs.Add(process, proof);
        return true;
    }

    internal async Task<string?> AttestLinuxChildAsync(Process process, string path, string acceptedDigest,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsLinux() || process.HasExited) return null;
        ProcessStartInfo launch;
        try { launch = process.StartInfo; }
        catch (InvalidOperationException) { return null; }
        if (launch.ArgumentList is not ["-c", var config] || launch.FileName != path ||
            !Path.IsPathFullyQualified(config) || Path.GetFileName(config) != "frpc.toml" ||
            acceptedDigest is not { Length: 64 } || !acceptedDigest.All(char.IsAsciiHexDigitUpper)) return null;
        using var opened = Authorized(path, false);
        var proof = new Proof(process.Id, process.StartTime.ToUniversalTime().Ticks, path, config, opened.Stamp, acceptedDigest);
        return await CheckAsync(process, proof, opened, ct);
    }

    internal async Task<string?> AttestAsync(Process process, string path, string acceptedDigest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!proofs.TryGetValue(process, out var proof) || proof.Path != path || proof.Digest != acceptedDigest) return null;
        using var opened = Authorized(path, false);
        return await CheckAsync(process, proof, opened, ct);
    }

    private async Task<string?> CheckAsync(Process process, Proof proof, Opened opened, CancellationToken ct)
    {
        using var file = new FileStream(opened.Handle, FileAccess.Read);
        if (!Current(process, proof, opened) || !await MatchesAsync(file, proof.Digest, ct) ||
            Identify(proof.Path) != proof.Stamp || !Current(process, proof, opened)) return null;
        return proof.Stamp + ":" + proof.Digest;
    }

    private static async Task<bool> MatchesAsync(FileStream file, string digest, CancellationToken ct)
    {
        var length = file.Length;
        if (length is <= 0 or > 128 * 1024 * 1024) return false;
        var hash = await SHA256.HashDataAsync(file, ct);
        return file.Length == length && file.Position == length && Convert.ToHexString(hash) == digest;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        uint flags, System.Text.StringBuilder name, ref int size);

    private static bool Current(Process process, Proof proof, Opened opened)
    {
        if (process.StartInfo.FileName != proof.Path || process.StartInfo.ArgumentList is not ["-c", var config] ||
            config != proof.Configuration || process.HasExited || process.Id != proof.Pid || process.StartTime.ToUniversalTime().Ticks != proof.Start ||
            opened.Stamp != proof.Stamp) return false;
        if (OperatingSystem.IsWindows())
        {
            // MainModule depends on the child loader finishing initialization. Query
            // the image through the retained process handle while the image is pinned.
            var length = 4096;
            var buffer = new System.Text.StringBuilder(length);
            return QueryFullProcessImageName(process.SafeHandle, 0, buffer, ref length) &&
                string.Equals(buffer.ToString(), proof.Path, StringComparison.OrdinalIgnoreCase);
        }
        if (!OperatingSystem.IsLinux()) return false;
        var image = $"/proc/{process.Id}/exe";
        if (new FileInfo(image).LinkTarget != proof.Path) return false;
        var args = System.Text.Encoding.UTF8.GetBytes($"{proof.Path}\0-c\0{proof.Configuration}\0");
        if (args.Length > 16384) return false;
        using (var command = File.OpenRead($"/proc/{process.Id}/cmdline"))
        {
            var actualArgs = new byte[args.Length];
            command.ReadExactly(actualArgs);
            if (command.ReadByte() != -1 || !actualArgs.AsSpan().SequenceEqual(args)) return false;
        }
        using var running = File.OpenHandle(image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        const uint mask = 0x1105;
        return statx(running, "", 0x1000, mask, out var actual) == 0 && (actual.Mask & mask) == mask &&
            actual.Links == 1 && (actual.Mode & 0xf000) == 0x8000 &&
            opened.Identity == $"linux:{actual.Major:x8}:{actual.Minor:x8}:{actual.Inode:x16}:{actual.Mount:x16}";
    }
}
