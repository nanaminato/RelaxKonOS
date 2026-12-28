using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class NginxWindowsPublication
{
    private static void VerifyReplacement(Pending pending, NginxNativeInventory.WindowsCandidate current, uint pid)
    {
        if (pending.IndependentMaster is not (> 4 and <= int.MaxValue) ||
            !pending.Snapshot.Proof.Running || pid == pending.IndependentMaster ||
            current.IndependentMaster != pid || current.Instance.Stamp == pending.Snapshot.Graph.InstanceStamp)
            throw new InvalidDataException();

        // A reused PID, an unreadable process or a running old master blocks closure.
        using var replacement = Process.GetProcessById(checked((int)pid));
        if (replacement.HasExited || replacement.StartTime.ToUniversalTime() <= pending.Snapshot.CapturedAt.UtcDateTime)
            throw new InvalidDataException();
        try
        {
            using var previous = Process.GetProcessById((int)pending.IndependentMaster.Value);
        }
        catch (ArgumentException) { return; }
        throw new InvalidDataException();
    }

    // Local verification never exchanges a file or starts a service.
    internal static async Task<int> ReconcileAsync(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 77;
        var lookup = args is ["pending"];
        Guid id = default;
        uint? replacement = null;
        if (args is [_, _, "--new-master", var value])
        {
            if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
                pid is <= 4 or > int.MaxValue || pid.ToString(CultureInfo.InvariantCulture) != value) return 64;
            replacement = pid;
        }
        if (!lookup && (args.Length != (replacement == null ? 2 : 4) || args[1] is not ("candidate" or "original") ||
            !Guid.TryParseExact(args[0], "D", out id) || id == Guid.Empty)) return 64;
        try
        {
            if (!Directory.Exists(Recovery)) return 66;
            using var journal = Journal(false);
            using var lease = Lease();
            var pending = journal.Read<Pending>(Marker);
            if (lookup)
            {
                if (pending == null) return 66;
                Console.WriteLine(pending.Snapshot.Operation.ToString("D"));
                return 0;
            }
            var original = args[1] == "original";
            var outcome = original ? SiteChangeOutcome.ReconciledOriginal : SiteChangeOutcome.ReconciledCandidate;
            if (journal.Read<Final>(Receipt(id)) is { } prior)
            {
                if (prior.Result.OperationId != id) return 78;
                if (pending?.Snapshot.Operation == id) Retire(journal, pending);
                return prior.Result.Outcome == outcome ? 0 : 78;
            }
            if (pending == null || pending.Snapshot.Operation != id) return 78;

            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "RelaxKonOS", "privileged-helper", "helper.json");
            WindowsModuleHostSecurity.RequireProtected(file);
            var configuration = JsonSerializer.Deserialize<WindowsHelperServiceConfiguration>(File.ReadAllBytes(file),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true, AllowDuplicateProperties = false })
                ?? throw new InvalidDataException();
            configuration.Validate();
            configuration.VerifyCurrentExecutable();
            if (configuration.ToPipeConfiguration().WindowsRuntimes is not { NativeNginxPublication: true } runtimes) return 78;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var grant = await CurrentAsync(runtimes, pending, original, timeout.Token, replacement);
            using var materials = TlsFiles.Pin(grant, timeout.Token);
            if (!await ValidateAsync(grant, grant.Original.Bytes, timeout.Token)) return 78;
            // Hold both process handles through the last identity and document check.
            using var live = grant.Probes is { } probes
                ? new Live(grant, probes.Checks(grant.Policy, grant.Offer, SiteFieldKind.ServerName), timeout.Token) : null;
            if (live != null && !await live.VerifyAsync(true, timeout.Token)) return 78;
            await CurrentAsync(runtimes, pending, original, timeout.Token, replacement);
            if (live != null && !live.SameWorkers(timeout.Token)) return 78;
            bool? probed = live == null ? null : true;
            var result = new SiteChangeResult(id, outcome, outcome.ToString(), null, true, null, probed, true);
            result.OnDeserialized();
            var final = new Final(pending.Actor, pending.RequestHash, result);
            journal.Create(Receipt(id), final);
            if (journal.Read<Final>(Receipt(id)) != final) return 78;
            Retire(journal, pending);
            return 0;
        }
        catch (Exception e) when (NginxNativeInventory.Unavailable(e) || e is JsonException or CryptographicException or FormatException)
        { return 78; }
    }
}
