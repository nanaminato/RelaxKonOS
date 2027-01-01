using Microsoft.Data.Sqlite;

namespace RelaxKonOS.Server.Proxy;

// The scheduler writes uppercase Guid parameters. Subscription receipts use lowercase
// D strings. Never infer settlement from the state column alone.
internal static class SubscriptionClaimEvidence
{
    internal static bool Settled(SqliteTransaction tx, bool provisioned, Guid? subscription = null)
    {
        using var command = tx.Connection!.CreateCommand();
        command.Transaction = tx;
        if (subscription.HasValue) command.Parameters.AddWithValue("$subscription", subscription.Value);
        if (provisioned)
        {
            command.CommandText = """
                SELECT TaskId, SlotUtc, ExecutorId, OperationId, State FROM p4_task_claims
                """ + (subscription.HasValue ? " WHERE TaskId=$subscription COLLATE NOCASE" : "") +
                " ORDER BY TaskId COLLATE BINARY, SlotUtc";
            using var claims = command.ExecuteReader();
            string? last = null;
            long previous = 0;
            while (claims.Read())
            {
                if (claims[0] is not string task || !ClaimId(task) || claims[1] is not long slot ||
                    slot is < -62135596800 or > 253402300799 || slot % 3600 != 0 ||
                    last == task && slot == previous ||
                    claims[2] is not string writer || claims[3] is not string operation || !ClaimId(operation) ||
                    claims[4] is not string state || state is not ("Completed" or "Failed")) return false;
                if (writer != SubscriptionSchedule.DraftExecutor(true) && writer != SubscriptionSchedule.DraftExecutor(false) &&
                    !(state == "Failed" && (writer == SubscriptionSchedule.FetchExecutor(true) ||
                        writer == SubscriptionSchedule.FetchExecutor(false)))) return false;
                last = task;
                previous = slot;
            }
        }

        // Manual edits supersede scheduled receipts. Only the last recorded draft
        // must still match its slot. Failed fetches have no draft receipt.
        command.CommandText = """
            SELECT s.subscription_id,s.last_draft_refresh_operation_id,s.last_draft_executor,
                   s.last_draft_slot,s.last_draft_not_applied_at,
            """ + (provisioned ? """
                (SELECT COUNT(*) FROM p4_task_claims c
                 WHERE c.OperationId=upper(s.last_draft_refresh_operation_id) COLLATE BINARY),
                (SELECT COUNT(*) FROM p4_task_claims c
                 WHERE c.OperationId=upper(s.last_draft_refresh_operation_id) COLLATE BINARY
                   AND c.TaskId=upper(s.subscription_id) COLLATE BINARY
                   AND c.ExecutorId=s.last_draft_executor COLLATE BINARY AND c.SlotUtc=s.last_draft_slot
                   AND c.State COLLATE BINARY=CASE WHEN s.last_draft_not_applied_at IS NULL THEN 'Completed' ELSE 'Failed' END)
                """ : "0,0") + """
             FROM proxy_subscriptions s
             WHERE (s.last_draft_refresh_operation_id IS NOT NULL OR s.last_draft_executor IS NOT NULL
                    OR s.last_draft_slot IS NOT NULL OR s.last_draft_not_applied_at IS NOT NULL)
            """ + (subscription.HasValue ? " AND s.subscription_id=$subscription COLLATE NOCASE" : "");
        using var receipts = command.ExecuteReader();
        while (receipts.Read())
        {
            if (receipts[0] is not string task || !ReceiptId(task) ||
                receipts[1] is not string operation || !ReceiptId(operation) ||
                receipts[2] is not string writer) return false;
            if (!receipts.IsDBNull(4) && (receipts[4] is not string timestamp ||
                !DateTimeOffset.TryParseExact(timestamp, "O", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _))) return false;
            if (writer == "manual")
            {
                if (!receipts.IsDBNull(3) || receipts[5] is not 0L) return false;
            }
            else if (receipts[3] is not long || receipts[5] is not 1L || receipts[6] is not 1L ||
                writer != SubscriptionSchedule.DraftExecutor(true) && writer != SubscriptionSchedule.DraftExecutor(false))
                return false;
        }
        return true;
    }

    private static bool ClaimId(string text) => Guid.TryParseExact(text, "D", out var id) &&
        id != Guid.Empty && id.ToString("D").ToUpperInvariant() == text;
    private static bool ReceiptId(string text) => Guid.TryParseExact(text, "D", out var id) &&
        id != Guid.Empty && id.ToString("D") == text;
}
