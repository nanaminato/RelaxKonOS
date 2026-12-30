using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.Files;
using static RelaxKonOS.Server.WebServer.PersonalNginxApproval;

namespace RelaxKonOS.Server.WebServer;

internal static partial class PersonalNginxRetention
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint id);

    internal static bool Commit(PersonalNginxApproval approval, Func<bool> current, Action starting,
        Func<bool> commitReceipt, CancellationToken ct)
    {
        _ = Connection(out var hash);
        var root = NginxRetainedTree.PersonalRoot(OwnerSid);
        var payload = Path.Combine(root, "payload");
        var executable = Path.Combine(payload, "RelaxKonOS.PrivilegedHelper.exe");
        var reader = new PinnedDirectoryReader([root]);
        NginxRetainedTree.RequireProtected(payload, true);
        NginxRetainedTree.RequireProtected(executable, false);
        if (reader.Digest(executable, reader.Identify(executable), 128 * 1024 * 1024) != hash ||
            !approval.Valid(DateTimeOffset.UtcNow) || !current()) return false;
        var nonce = Guid.NewGuid();
        try
        {
            using var worker = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = payload,
                WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { Command, nonce.ToString("N"), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            });
            if (worker == null) return false;
            using var pipe = new NamedPipeClientStream(".", PipeName(nonce), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.WriteThrough, TokenImpersonationLevel.Identification);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            pipe.ConnectAsync(15000, timeout.Token).GetAwaiter().GetResult();
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != worker.Id ||
                worker.HasExited || !approval.Valid(DateTimeOffset.UtcNow) || !current()) return false;
            return Coordinate(pipe, approval, current, starting, commitReceipt, timeout.Token) &&
                worker.WaitForExit(15000) && worker.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or TimeoutException or OperationCanceledException)
        { return false; }
    }

    internal static bool Coordinate(PipeStream pipe, PersonalNginxApproval approval, Func<bool> current,
        Action starting, Func<bool> commitReceipt, CancellationToken ct)
    {
        approval.WriteTo(pipe, ct);
        if (Read(pipe, ct) != Begin || !approval.Valid(DateTimeOffset.UtcNow) || !current()) return false;
        starting();
        Send(pipe, Accepted, ct);
        // A fresh removal asks twice, a resumed one once. No commit is possible
        // until the worker has rechecked authority while holding the selected tree.
        for (var checks = 0; checks <= 2; checks++)
        {
            var stage = Read(pipe, ct);
            if (!approval.Valid(DateTimeOffset.UtcNow) || !current()) return false;
            if (stage == CommitStage && checks >= (approval.Check.Target.Recovery == null ? 2 : 1))
            {
                if (!commitReceipt()) return false;
                Send(pipe, Accepted, ct);
                return Read(pipe, ct) == Finished;
            }
            if (stage != CheckGrant || checks == 2) return false;
            Send(pipe, Accepted, ct);
        }
        return false;
    }
}
