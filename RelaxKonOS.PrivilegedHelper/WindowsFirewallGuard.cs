using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// Started by the operator on a separate channel. The service never supplies
// an address, rule name, program, path or action to this process.
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsFirewallGuard
{
    private const string Pipe = "RelaxKonOS.Firewall.Guard";
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemAccount = new(WellKnownSidType.LocalSystemSid, null);
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));
    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Windows firewall guard precondition failed");
    }

    private sealed record Profile(Guid WindowsId, string Source, string Server, int Allowed, int Denied, int Management,
        int Target, string Before, string After)
    {
        internal string Name => WindowsFirewallLocalRule.Prefix + WindowsId.ToString("N");
        internal string Port => Target.ToString(System.Globalization.CultureInfo.InvariantCulture);
        internal void Validate()
        {
            Require(WindowsId != Guid.Empty && WindowsFirewallLocalRule.Address(Source) &&
                WindowsFirewallLocalRule.Address(Server) && Source != Server &&
                Before is "allow" or "deny" or "absent" && After is "allow" or "deny" or "absent" && Before != After);
            int[] ports = [Allowed, Denied, Management, Target];
            Require(ports.All(port => port is > 0 and <= 65535) && Target >= 1024 && ports.Distinct().Count() == 4);
        }
    }

    private sealed record Review(Profile Profile, string Native, string Expected, string References, string Console,
        DateTimeOffset Expires);
    private sealed record Checks(bool AllowedPath, bool DeniedPath, bool ManagementPath)
    {
        internal bool Passed => AllowedPath && DeniedPath && ManagementPath;
    }
    private readonly Profile profile;
    private readonly string console = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly DateTimeOffset expires = DateTimeOffset.UtcNow.AddMinutes(5);
    private readonly Stopwatch age = Stopwatch.StartNew();
    private Review? review;
    private bool used;

    private readonly Guid? verifyRemoval;

    private WindowsFirewallGuard(Profile profile, Guid? verifyRemoval) =>
        (this.profile, this.verifyRemoval) = (profile, verifyRemoval);

    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            Require(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) &&
                Console.IsInputRedirected && Console.IsOutputRedirected);
            if (args is ["--windows-firewall-transaction"]) return Transaction();
            Require(args.Length is 10 or 12 && args[0] == "--windows-firewall-guard");
            var p = new Profile(Guid.ParseExact(args[1], "N"), args[2], args[3], int.Parse(args[4]), int.Parse(args[5]),
                int.Parse(args[6]), int.Parse(args[7]), args[8], args[9]);
            p.Validate();
            Guid? removal = null;
            if (args.Length == 12)
            {
                Require(args[10] == "--verify-removal" && p.Before == "absent");
                removal = Guid.ParseExact(args[11], "D");
                Require(removal != Guid.Empty);
            }
            await new WindowsFirewallGuard(p, removal).ListenAsync();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Firewall guard stopped: " + e.GetType().Name);
            return 1;
        }
    }

    internal static async Task<byte[]> ExchangeAsync(FirewallGuardRequest command, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", Pipe, PipeAccessRights.ReadWrite | PipeAccessRights.ReadPermissions,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
        await pipe.ConnectAsync(2000, ct);
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        Require(Admins.Equals(owner) || SystemAccount.Equals(owner));
        await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(command, Json), ct);
        await pipe.WriteAsync("\n"u8.ToArray(), ct);
        return await ReadAsync(pipe, 4096, ct);
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int limit, CancellationToken ct)
    {
        var bytes = new byte[limit + 1];
        int used = 0;
        while (used < bytes.Length)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(used), ct);
            if (count == 0) break;
            used += count;
            if (bytes[used - 1] == '\n' && used > 1) return bytes[..(used - 1)];
        }
        throw new InvalidDataException();
    }

    private async Task ListenAsync()
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(Admins);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        foreach (var sid in new[] { Admins, SystemAccount })
            acl.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 1024, 4096, acl);
        while (true)
        {
            await pipe.WaitForConnectionAsync();
            try
            {
                using var read = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var request = JsonSerializer.Deserialize<FirewallGuardRequest>(await ReadAsync(pipe, 512, read.Token), Json);
                var response = await HandleAsync(request ?? throw new InvalidDataException());
                using var write = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(response, Json), write.Token);
                await pipe.WriteAsync("\n"u8.ToArray(), write.Token);
                // Do not disconnect until the client has consumed the reply.
                Require(await pipe.ReadAsync(new byte[1], write.Token) == 0);
            }
            catch (Exception error) { Console.Error.WriteLine("Guard refused request: " + error.GetType().Name); }
            finally { pipe.Disconnect(); }
        }
    }

    private async Task<Checks> ChallengeAsync(string action)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Console.WriteLine(JsonSerializer.Serialize(new[] { nonce, Hash(profile) }));
        Console.Out.Flush();
        var line = await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(5));
        var result = JsonSerializer.Deserialize<string[]>(line ?? throw new EndOfStreamException());
        if (result is not [var echo, var allowed, var denied, var management, var target] || echo != nonce)
            throw new InvalidDataException();
        return new(allowed == "open" && (action != "allow" || target == "open"),
            denied == "timeout" && (action == "allow" || target == "timeout"), management == "open");
    }

    private async Task<object> HandleAsync(FirewallGuardRequest request)
    {
        if (verifyRemoval is Guid selected)
        {
            Require(request.Id == selected && request.Phase is "receipt" or "check" &&
                age.Elapsed < TimeSpan.FromMinutes(5) && request.Deadline == null);
            return await VerifyRemovalAsync(selected, request);
        }
        if (request == new FirewallGuardRequest("inspect"))
        {
            Require(!used && age.Elapsed < TimeSpan.FromMinutes(5) && (await ChallengeAsync(profile.Before)).Passed);
            var proposal = Inspect(profile, console, expires);
            Require(review == null || review == proposal);
            review = proposal;
            return new
            {
                profile.WindowsId, profile.Source, profile.Port, profile.Before, profile.After,
                Selector = Hash(profile.Name), review.Native, review.Expected, review.References,
                Management = Hash(new { profile.Server, profile.Management }), review.Console,
                Recovery = Hash(review), review.Expires
            };
        }

        var id = request.Id ?? throw new InvalidDataException();
        Require(id != Guid.Empty);
        var receipt = ReadReceipt(id);
        if (receipt != null)
        {
            Require(receipt.Profile == Hash(profile) && receipt.RecoveryRevision == request.Recovery);
            if (request.Phase == "receipt") return receipt.Public();
            if (request.Phase == "check")
            {
                var action = receipt.Outcome == Outcome.Applied ? profile.After : profile.Before;
                var checks = await ChallengeAsync(action);
                return new { NativeRevision = Observe(profile, action), checks.AllowedPath, checks.DeniedPath, checks.ManagementPath };
            }
            Require(request.Phase == "restore" && receipt.Outcome == Outcome.Applied && review != null &&
                request.Recovery == Hash(review) && age.Elapsed < TimeSpan.FromMinutes(5));
            return Restore(review!, receipt).Public();
        }

        Require(!used && request.Phase == "apply" && request.Deadline > 0 && review != null &&
            request.Recovery == Hash(review) && age.Elapsed < TimeSpan.FromMinutes(5));
        used = true;
        Require((await ChallengeAsync(profile.Before)).Passed);
        // The worker owns both the actual mutation and compensation. EOF on
        // its private stdin before confirmation requests a conditional undo.
        using var worker = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { "--windows-firewall-transaction" }, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        }) ?? throw new IOException();
        try
        {
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new Job(id, review!, request.Deadline!.Value)));
            var result = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(32));
            if (result == "applied" && (await ChallengeAsync(profile.After)).Passed)
                await worker.StandardInput.WriteLineAsync("confirm");
        }
        finally { worker.StandardInput.Close(); }
        await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        receipt = ReadReceipt(id) ?? throw new InvalidDataException();
        Require(receipt.Profile == Hash(profile) && receipt.RecoveryRevision == request.Recovery);
        return receipt.Public();
    }
}
