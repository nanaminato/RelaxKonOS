using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.WebServer.Native;
using System.Runtime.InteropServices;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class NginxNativePublication
{
    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int Exchange(SafeFileHandle original, string name, SafeFileHandle staged, string temporary, uint flags);

    private static async Task<Grant> StableAsync(Plan plan, NginxFileImage expected, CancellationToken ct)
    {
        var path = plan.Change.Patch.Origin.Path;
        var observed = await new NginxConfigurationReader(plan.Configs, TimeProvider.System)
            .ReadGraphAsync(plan.Instance.Stamp, Entry, ct);
        var grant = Authorize(plan.Instance, observed, plan.Grant.Kind, ct);
        if (grant.Policy != plan.Grant.Policy || grant.PolicyStamp != plan.Grant.PolicyStamp
            || grant.Inputs.Any(pair => pair.Key != path
                && pair.Value != plan.Grant.Inputs[pair.Key])) throw new IOException();
        var file = await plan.Configs.CaptureAsync(path, ct);
        if (file.PathStamp != expected.PathStamp || file.Identity != expected.Identity || file.Security != expected.Security
            || !file.Bytes.AsSpan().SequenceEqual(expected.Bytes)) throw new IOException();
        return grant;
    }

    // Exclusive publication lease, trusted parent, compare both inodes after the atomic exchange.
    // Never unlink a displaced file unless its identity and contents match the captured image.
    private static async Task<NginxFileImage> SwapAsync(Plan plan, NginxFileImage expected, byte[] replacement,
        string stamp, int pid, CancellationToken ct)
    {
        const string parent = Root + "/conf.d";
        using var directory = Open(parent, true, ct);
        var name = plan.Grant.Policy.Target;
        var path = parent + "/" + name;
        var staged = ".rk-" + Guid.NewGuid().ToString("N");
        var temp = Pinned(directory) + "/" + staged;
        using var input = Open(path, false, ct);
        Require(Inspect(input, false).Stamp == stamp && path == plan.Change.Patch.Origin.Path);
        var swapped = false;
        var safe = false;
        try
        {
            await using (var output = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                safe = true;
                await output.WriteAsync(replacement, ct);
                File.SetUnixFileMode(output.SafeFileHandle, (UnixFileMode)expected.Security.Attributes);
                output.Flush(true);
            }
            using var prepared = Open(parent + "/" + staged, false, ct);
            var stagedId = Inspect(prepared, false).Identity;
            var stagedImage = await plan.Configs.CaptureAsync(parent + "/" + staged, ct);
            Require(stagedImage.Security == expected.Security && stagedImage.Bytes.AsSpan().SequenceEqual(replacement));
            if (await OwnerAsync(plan, ct) != pid) throw new IOException();
            var grant = await StableAsync(plan, expected, ct);
            Require(grant.Inputs[path] == stamp);
            if (expected == plan.Original)
                Require(plan.Change.Preview.ExpiresAtUtc > DateTimeOffset.UtcNow && grant.Stamp == plan.Grant.Stamp);
            Recheck(path, input, false, stamp, ct);
            if (Exchange(directory, name, directory, staged, 2) != 0) throw new IOException();
            swapped = true;
            LinuxDirectorySync.Flush(parent);
            using var current = Open(path, false, ct);
            using var previous = Open(parent + "/" + staged, false, ct);
            Require(Inspect(current, false).Identity == stagedId
                && Inspect(previous, false).Identity == Inspect(input, false).Identity);
            var old = await plan.Configs.CaptureAsync(parent + "/" + staged, ct);
            var written = await plan.Configs.CaptureAsync(path, ct);
            Require(old.Identity == expected.Identity && old.Security == expected.Security
                && old.Bytes.AsSpan().SequenceEqual(expected.Bytes) && written.Identity == stagedImage.Identity
                && written.Security == expected.Security && written.Bytes.AsSpan().SequenceEqual(replacement));
            File.Delete(temp);
            LinuxDirectorySync.Flush(parent);
            return written;
        }
        finally { if (!swapped && safe) File.Delete(temp); }
    }
}
