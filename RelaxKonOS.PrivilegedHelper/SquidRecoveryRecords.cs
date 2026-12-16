using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.PrivilegedHelper;

// The read-only probe and the existing writers use the same durable record shapes.
internal static partial class SquidOperations
{
    private const string DirectoryPath = "/etc/squid";
    private const string ConfigurationPath = DirectoryPath + "/squid.conf";
    private const string BackupPath = DirectoryPath + "/relaxkonos.previous.conf";
    private const string PendingPath = DirectoryPath + "/relaxkonos.pending";

    private const string PublicationDirectory = DirectoryPath + "/relaxkonos-publications";

    private sealed record PublicationRecord(Guid OperationId, string CandidateHash, bool AdoptExisting,
        string PreviousHash, SquidPublicationReceipt? Receipt);

    private static bool ValidHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private const string LifecyclePendingPath = DirectoryPath + "/relaxkonos-lifecycle.pending";
    private const string LifecycleDirectory = DirectoryPath + "/relaxkonos-lifecycle";
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record LifecycleRecord([property: JsonRequired] Guid OperationId,
        [property: JsonRequired] SquidServiceAction Action, [property: JsonRequired] bool Completed);

    private const string AccountPendingPath = DirectoryPath + "/relaxkonos-account.pending";
    private const string AccountReceiptDirectory = DirectoryPath + "/relaxkonos-account-operations";
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record AccountRecord([property: JsonRequired] Guid OperationId,
        [property: JsonRequired] string RequestIdentity, [property: JsonRequired] SquidAccountReceipt? Receipt);

    private static bool KnownAccountProblem(string? problem) => problem is "squid.accounts.exists" or "squid.accounts.limit"
        or "squid.accounts.not_found" or "squid.accounts.last_enabled_required" or "squid.accounts.failed_rolled_back";
}
