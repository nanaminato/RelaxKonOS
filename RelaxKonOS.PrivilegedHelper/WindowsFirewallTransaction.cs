using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using RelaxKonOS.Protocol.Firewall;
using static RelaxKonOS.PrivilegedHelper.WindowsFirewallLocalRule;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsFirewallGuard
{
    private enum Outcome { Unknown, Rejected, Applied, Restored, RemovalObserved }
    private sealed record Receipt(Guid OperationId, string Profile, string RecoveryRevision, Outcome Outcome, string NativeRevision)
    {
        internal object Public() => new { OperationId, RecoveryRevision, Outcome, NativeRevision };
    }
    private sealed record Job(Guid Id, Review Review, long Deadline);
    private const string Journal = @"SOFTWARE\RelaxKonOS.Firewall.Guard";
    private const string Installer = @"SOFTWARE\RelaxKonOS.Server.Firewall";

    private static RegistryKey OpenJournal()
    {
        var acl = new RegistrySecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(Admins);
        foreach (var sid in new[] { Admins, SystemAccount })
            acl.AddAccessRule(new RegistryAccessRule(sid, RegistryRights.FullControl, AccessControlType.Allow));
        var key = Registry.LocalMachine.CreateSubKey(Journal, RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryOptions.None, acl);
        var actual = key.GetAccessControl();
        if (actual.AreAccessRulesProtected && actual.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner &&
            (owner == Admins || owner == SystemAccount) &&
            actual.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
                .All(r => r.IdentityReference == Admins || r.IdentityReference == SystemAccount))
            return key;
        key.Dispose();
        throw new UnauthorizedAccessException();
    }

    private static Receipt? ReadReceipt(Guid id)
    {
        using var db = OpenJournal();
        var raw = db.GetValue(id.ToString("N"), null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw == null) return null;
        if (raw is not byte[] { Length: > 0 and < 4096 } bytes ||
            JsonSerializer.Deserialize<Receipt>(bytes) is not { } receipt || receipt.OperationId != id ||
            !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(receipt))) throw new InvalidDataException();
        return receipt;
    }

    private static Receipt Save(Receipt? expected, Receipt next)
    {
        using var db = OpenJournal();
        Require(ReadReceipt(next.OperationId) == expected);
        db.SetValue(next.OperationId.ToString("N"), JsonSerializer.SerializeToUtf8Bytes(next), RegistryValueKind.Binary);
        db.Flush();
        Require(ReadReceipt(next.OperationId) == next);
        return next;
    }

    private static T Locked<T>(Func<T> work)
    {
        using var mutex = new Mutex(false, @"Global\RelaxKonOS.Firewall");
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new TimeoutException(); }
        catch (AbandonedMutexException) { }
        try { return work(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static string Entries(string path, string excluded, bool required)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        if (key == null && !required) return Hash("absent");
        if (key == null) throw new InvalidDataException();
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in key.GetValueNames())
        {
            if (string.Equals(name, excluded, StringComparison.OrdinalIgnoreCase))
            {
                Require(required && name == excluded);
                continue;
            }
            if (key.GetValueKind(name) != RegistryValueKind.String ||
                key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value)
                throw new InvalidDataException();
            entries.Add(name, value);
        }
        return Hash(entries);
    }

    private static int ActiveProfile()
    {
        var instance = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
        try
        {
            dynamic policy = instance;
            int mask = policy.CurrentProfileTypes;
            Require(mask is 1 or 2 or 4 && (int)policy.LocalPolicyModifyState == 0 &&
                (bool)policy.FirewallEnabled[mask] && !(bool)policy.BlockAllInboundTraffic[mask] &&
                (int)policy.DefaultInboundAction[mask] == 0);
            return mask;
        }
        finally { Marshal.FinalReleaseComObject(instance); }
    }

    // Bind the full local rule store, CIM observation, installer references
    // and effective profile. Only the exact selected rule can differ.
    private static Review Snapshot(Profile p, string action, string console, DateTimeOffset expires)
    {
        var mask = ActiveProfile();
        var references = Entries(Installer, p.Port, false);
        var store = Entries(Store, p.Name, true);
        WindowsFirewallSnapshot state = WindowsFirewallObservation.Read();
        Require(state.DeniedFilters == WindowsFilterSources.None && state.ReadFilters == WindowsFilterSources.All && state.Profiles is { Length: 3 } &&
            state.Rules.All(r => !r.DuplicateId && r.Application != null && r.Service != null && r.Ports != null &&
                r.Addresses != null && r.Interfaces != null && r.InterfaceType != null));
        var target = state.Rules.SingleOrDefault(r => string.Equals(r.Id, p.Name, StringComparison.OrdinalIgnoreCase));
        using var key = Registry.LocalMachine.OpenSubKey(Store) ?? throw new InvalidDataException();
        var raw = key.GetValue(p.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (action == "absent") Require(raw == null && target == null);
        else
        {
            Require(raw is string value && value == Definition(action, p.Source, p.Port) &&
                key.GetValueKind(p.Name) == RegistryValueKind.String && target != null && target.Id == p.Name &&
                target.Action == (action == "allow" ? 2 : 4) &&
                Matches(target, value) &&
                target.Addresses?.Remote is [var source] && source == p.Source &&
                target.Ports?.Local is [var port] && port == p.Port);
        }
        var other = state.Rules.Where(r => r != target).ToArray();
        Require(!other.Any(r => r.Direction == 1 && r.Ports?.Local?.Contains(p.Port) == true &&
            r.Ports.Protocol is "TCP" or "Any"));
        Require(mask == ActiveProfile() && references == Entries(Installer, p.Port, false) && store == Entries(Store, p.Name, true));
        var context = Hash(new { mask, references, store, state.Profiles, other, p.Name });
        string Revision(string a) => Hash(new { context, definition = a == "absent" ? null : Definition(a, p.Source, p.Port) });
        return new(p, Revision(p.Before), Revision(p.After), references, console, expires);
    }

    private static Review Inspect(Profile p, string console, DateTimeOffset expires) =>
        Locked(() => Snapshot(p, p.Before, console, expires));

    private static string Observe(Profile p, string action) => Locked(() =>
    {
        var snapshot = Snapshot(p, action, "", default);
        return action == p.After ? snapshot.Expected : snapshot.Native;
    });

    private static void Change(Review review, bool restore, long deadline = 0)
    {
        var p = review.Profile;
        p.Validate();
        var (before, after) = restore ? (p.After, p.Before) : (p.Before, p.After);
        Require(Snapshot(p, before, review.Console, review.Expires) == review);
        var action = after == "allow" ? "Allow" : "Block";
        // All interpolated fields are fixed values, a GUID, an integer or
        // a canonical IPv4 literal. No script text crosses the Helper channel.
        var command = after == "absent"
            ? $@"NetSecurity\Remove-NetFirewallRule -Name '{p.Name}' -PolicyStore PersistentStore -Confirm:$false"
            : before == "absent"
                ? $@"NetSecurity\New-NetFirewallRule -Name '{p.Name}' -DisplayName 'RelaxKonOS TCP {p.Port}' -PolicyStore PersistentStore -Enabled True -Profile Any -Direction Inbound -Protocol TCP -LocalPort {p.Port} -RemoteAddress '{p.Source}' -Action {action}"
                : $@"NetSecurity\Set-NetFirewallRule -Name '{p.Name}' -PolicyStore PersistentStore -Action {action}";
        var script = @"$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';" +
            @"Import-Module ($PSHOME+'\Modules\NetSecurity\NetSecurity.psd1');$null=" + command;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Environment.SystemDirectory,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }
        };
        if (!restore) Require(DateTimeOffset.UtcNow < review.Expires && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < deadline);
        using var process = Process.Start(start) ?? throw new IOException();
        process.StandardInput.Close();
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        // The pipe and guard have bounded deadlines. The independent worker must
        // retain its lock until NetSecurity actually exits: a timed-out child can
        // still commit. On lost confirmation the worker will compensate.
        process.WaitForExit();
        // A failed native command can still have committed. Never retry it.
        Require(Snapshot(p, after, review.Console, review.Expires) == review);
    }

    private static Receipt Restore(Review review, Receipt receipt) => Locked(() =>
    {
        Require(ReadReceipt(receipt.OperationId) == receipt && receipt.RecoveryRevision == Hash(review));
        Change(review, true);
        return Save(receipt, receipt with { Outcome = Outcome.Restored, NativeRevision = review.Native });
    });

    private static int Transaction()
    {
        var job = JsonSerializer.Deserialize<Job>(Console.ReadLine() ?? throw new EndOfStreamException())
            ?? throw new InvalidDataException();
        var plan = job.Review;
        plan.Profile.Validate();
        Require(job.Id != Guid.Empty && plan.Expires <= DateTimeOffset.UtcNow.AddMinutes(5));
        var pending = new Receipt(job.Id, Hash(plan.Profile), Hash(plan), Outcome.Unknown, "");
        Locked(() =>
        {
            Save(null, pending);
            try { Change(plan, false, job.Deadline); }
            catch
            {
                if (Snapshot(plan.Profile, plan.Profile.Before, plan.Console, plan.Expires) == plan)
                    Save(pending, pending with { Outcome = Outcome.Rejected, NativeRevision = plan.Native });
                throw;
            }
            return true;
        });
        var confirmed = false;
        try
        {
            Console.WriteLine("applied");
            Console.Out.Flush();
            var confirmation = Task.Run(Console.ReadLine);
            if (confirmation.Wait(TimeSpan.FromSeconds(7)) && confirmation.Result == "confirm")
            {
                Locked(() =>
                {
                    Require(Snapshot(plan.Profile, plan.Profile.After, plan.Console, plan.Expires) == plan);
                    Save(pending, pending with { Outcome = Outcome.Applied, NativeRevision = plan.Expected });
                    return true;
                });
                confirmed = true;
            }
        }
        finally { if (!confirmed) Restore(plan, pending); }
        return 0;
    }
}
