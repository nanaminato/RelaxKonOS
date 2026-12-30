using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.WebServer;
using static RelaxKonOS.Server.WebServer.PersonalNginxApproval;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("windows")]
internal static class PersonalNginxRemoval
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint id);

    internal static int Run(string[] args)
    {
        if (args is not [Command, var channel, var process] || !Guid.TryParseExact(channel, "N", out var nonce) ||
            nonce == Guid.Empty || !uint.TryParse(process, out var pid) || pid == 0) return 64;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 77;
            var directory = Directory.GetParent(Environment.ProcessPath!)!.Parent!;
            var sid = directory.Name;
            var root = NginxRetainedTree.PersonalRoot(sid);
            var payload = Path.Combine(root, "payload");
            if (!string.Equals(Environment.ProcessPath, Path.Combine(payload, "RelaxKonOS.PrivilegedHelper.exe"),
                    StringComparison.OrdinalIgnoreCase)) return 77;
            var reader = new PinnedDirectoryReader([root]);
            var config = Path.Combine(root, "helper.json");
            NginxRetainedTree.RequireProtected(root, true);
            NginxRetainedTree.RequireProtected(payload, true);
            NginxRetainedTree.RequireProtected(config, false);
            var policy = JsonSerializer.Deserialize<WindowsHelperServiceConfiguration>(reader.ReadPinned(config, 1024 * 1024).Bytes.Span,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException();
            policy.Validate();
            policy.VerifyCurrentExecutable();
            var parent = Path.Combine(root, "webserver");
            if (policy.PersonalOwnerSid != sid || !string.Equals(policy.NginxRoot, Path.Combine(parent, "nginx"),
                    StringComparison.OrdinalIgnoreCase)) return 77;

            var owner = new SecurityIdentifier(sid);
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            using var pipe = NamedPipeServerStreamAcl.Create(PipeName(nonce), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.WriteThrough, 8192, 8192, security);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var ct = timeout.Token;
            pipe.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != pid) return 77;
            bool sameOwner = false;
            pipe.RunAsClient(() =>
            {
                using var remote = WindowsIdentity.GetCurrent(true);
                sameOwner = remote?.User is { } caller && owner.Equals(caller);
            });
            if (!sameOwner) return 77;
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var approval = ReadFrom(pipe, ct);
            var probe = approval.Check;
            var target = probe.Target;
            var tree = new NginxRetainedTree(parent);
            bool Confirm(byte stage)
            {
                if (!approval.Valid(DateTimeOffset.UtcNow)) return false;
                Send(pipe, stage, ct);
                return Read(pipe, ct) == Accepted && approval.Valid(DateTimeOffset.UtcNow);
            }
            if (!tree.Inspect(probe, ct) || !Confirm(Begin)) return 66;
            var pending = tree.Remove(target.Id, target.Revision, approval.PlanId, probe.Owner,
                target.Recovery?.Digest, target.Recovery?.ReceiptCommitted == true, () => Confirm(CheckGrant),
                () => { }, ct);
            if (pending == null || pending.Intent.PlanId != (target.Recovery?.OriginalPlanId ?? approval.PlanId) ||
                !Confirm(CommitStage) || !tree.Finish(pending)) return 66;
            Send(pipe, Finished, ct);
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException
            or JsonException or CryptographicException or InvalidOperationException or FormatException or OperationCanceledException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException) { return 66; }
    }
}
