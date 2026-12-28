using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Xml.Linq;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class WindowsFirewallGuard
{
    // Explicit verification only. Never replace the Unknown receipt with a
    // claim about which process removed the rule, or dispatch another edit.
    private sealed record Removal(DateTimeOffset CreatedAt, DateTimeOffset RemovedAt, long Added, long Deleted);
    private Removal? witnessed;

    private async Task<object> VerifyRemovalAsync(Guid id, FirewallGuardRequest request)
    {
        var pending = ReadReceipt(id);
        Require(pending is { Outcome: Outcome.Unknown, NativeRevision: "" } &&
            pending.Profile == Hash(profile) && pending.RecoveryRevision == request.Recovery);
        var evidence = VerifyEvents(profile);
        if (request.Phase == "receipt")
        {
            var original = Observe(profile, profile.Before);
            witnessed = evidence;
            return new
            {
                OperationId = id, pending!.RecoveryRevision, Outcome = Outcome.RemovalObserved,
                NativeRevision = original, evidence.CreatedAt, evidence.RemovedAt
            };
        }
        Require(witnessed == evidence);
        var checks = await ChallengeAsync(profile.Before);
        var native = Observe(profile, profile.Before);
        Require(ReadReceipt(id) == pending && VerifyEvents(profile) == evidence);
        return new { NativeRevision = native, checks.AllowedPath, checks.DeniedPath, checks.ManagementPath };
    }

    private static Removal VerifyEvents(Profile p)
    {
        Require(p.Before == "absent");
        // The transaction uses the installed Helper and Windows PowerShell.
        // Refuse verification if a previous writer might still be running.
        using var search = new ManagementObjectSearcher(
            "SELECT ProcessId,Name,CommandLine FROM Win32_Process WHERE Name='RelaxKonOS.PrivilegedHelper.exe' OR Name='powershell.exe'");
        using var processes = search.Get();
        foreach (ManagementObject process in processes)
        {
            using (process)
            {
                if (Convert.ToInt32(process["ProcessId"]) == Environment.ProcessId) continue;
                Require(process["Name"] is string name && !name.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase) &&
                    process["CommandLine"] is string command && !string.IsNullOrWhiteSpace(command) &&
                    !command.Contains("--windows-firewall-transaction", StringComparison.OrdinalIgnoreCase));
            }
        }
        const string log = "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall";
        var query = new EventLogQuery(log, PathType.LogName, $"*[EventData[Data[@Name='RuleId']='{p.Name}']]")
        {
            ReverseDirection = true
        };
        using var reader = new EventLogReader(query);
        using var deleted = reader.ReadEvent() ?? throw new InvalidDataException();
        using var added = reader.ReadEvent() ?? throw new InvalidDataException();
        using var extra = reader.ReadEvent();
        Require(extra == null && deleted.Id == 2052 && added.Id == 2097 &&
            added.RecordId > 0 && added.RecordId < deleted.RecordId && added.TimeCreated < deleted.TimeCreated);
        Dictionary<string, string> Fields(EventRecord record)
        {
            Require(record.ProviderName == "Microsoft-Windows-Windows Firewall With Advanced Security");
            var xml = XElement.Parse(record.ToXml());
            var data = xml.Descendants().Where(e => e.Name.LocalName == "Data")
                .ToDictionary(e => (string)e.Attribute("Name")!, e => e.Value);
            Require(data["RuleId"] == p.Name && data["RuleName"] == $"RelaxKonOS TCP {p.Port}" && data["ErrorCode"] == "0");
            return data;
        }
        var create = Fields(added);
        _ = Fields(deleted);
        Require(create["Origin"] == "1" && create["Active"] == "1" && create["Profiles"] == "2147483647" &&
            create["Action"] == (p.After == "allow" ? "3" : "2") && create["Protocol"] == "6" &&
            create["Direction"] == "1" && create["LocalPorts"] == p.Port && create["RemotePorts"] == "*" &&
            create["LocalAddresses"] == "*" && create["RemoteAddresses"] == $"{p.Source}-{p.Source}" &&
            create["ApplicationPath"] == "" && create["ServiceName"] == "" && create["PolicyAppId"] == "");
        return new(added.TimeCreated!.Value.ToUniversalTime(), deleted.TimeCreated!.Value.ToUniversalTime(),
            added.RecordId!.Value, deleted.RecordId!.Value);
    }
}
