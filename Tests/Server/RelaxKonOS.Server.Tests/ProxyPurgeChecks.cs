using System.Text.Json;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using System.Security.Cryptography;
using RelaxKonOS.Server.Stateless;

internal static class ProxyPurgeChecks
{
    internal static void Run(string root, Action<bool> checkCli)
    {
        var proxy = Path.Combine(Path.GetDirectoryName(root)!, OperatingSystem.IsWindows() ? "Proxy" : "proxy");
        var state = Directory.CreateDirectory(Path.Combine(proxy, "state")).FullName;
        var config = Directory.CreateDirectory(Path.Combine(proxy, "config")).FullName;
        var ledger = Path.Combine(state, ProxyOperationStore.LedgerFileName);
        var id = Guid.NewGuid();
        string Receipt(ProxyOperationState status, string code = "") => JsonSerializer.Serialize(new[]
        {
            new { IdempotencyKey = "private-key", Operation = new ProxyOperationDto(id,
                "proxy_server.runtime.action.start", status, "private-stage", code, null, null) }
        });

        void Reject(string path, string content, string resource, bool cli = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            var review = UninstallPlanCoordinator.ReviewPlatformPurge(root);
            TestAssert.Assert(!review.CanExecute && review.Blockers is [var reason] && reason.ResourceId == resource
                && !JsonSerializer.Serialize(review).Contains("private-"), "Lost or disclosed " + resource);
            if (cli) checkCli(false);
            TestAssert.Assert(File.ReadAllText(path) == content, "Purge review changed proxy evidence.");
            File.Delete(path);
        }

        foreach (var status in new[] { ProxyOperationState.Queued, ProxyOperationState.Running, ProxyOperationState.Interrupted })
            Reject(ledger, Receipt(status), "proxy.operations", status == ProxyOperationState.Running);
        Reject(ledger, Receipt(ProxyOperationState.Failed, ProxyProblemCodes.OperationInterrupted), "proxy.operations");
        var settled = Receipt(ProxyOperationState.Succeeded);
        Reject(ledger, settled.Replace("private-key", "private-key\",\"IdempotencyKey\":\"duplicate"), "proxy.operations");
        Reject(ledger, "", "proxy.operations", true);
        Reject(ledger + ".new", settled, "proxy.operations");
        foreach (var file in new[] { "proxy-tun-recovery.json", "proxy-tun-recovery.json.new", "mihomo-version-probe.pending" })
            Reject(Path.Combine(state, file), "private-marker", "proxy.operations");
        Reject(Path.Combine(state, "proxy-server.protected.uninstall"), "private-candidate", "proxy.inbound", true);
        Reject(Path.Combine(state, "inbound", "proxy-server.protected.uninstall"), "private-candidate", "proxy.inbound", true);
        Reject(Path.Combine(config, "inbound", "proxy-server.head.uninstall"), "private-candidate", "proxy.inbound", true);
        Reject(Path.Combine(state, "proxy-server.protected.staged.new"), "private-staging", "proxy.inbound");
        Reject(Path.Combine(state, "inbound", "proxy-server.protected"), "private-store", "proxy.inbound");
        Reject(Path.Combine(config, "inbound", "proxy-server.head.new"), "private-head", "proxy.inbound");
        Reject(Path.Combine(state, "mihomo-publication.protected"), "private-publication", "proxy.configuration");
        Reject(Path.Combine(config, "profiles", ".draft-private-profile"), "private-draft", "proxy.configuration", true);
        Reject(Path.Combine(config, "active.yaml"), "private-config", "proxy.configuration");
        Reject(Path.Combine(config, "private-id.publication"), "private-staging", "proxy.configuration");

        Reject(Path.Combine(state, "proxy-server.protected.retiring"), "private-pending", "proxy.inbound", true);
        Reject(Path.Combine(config, ProxyServerStore.ReceiptSeal + ".new"), "private-seal", "proxy.inbound");
        var active = OperatingSystem.IsWindows() ? Path.Combine(state, "inbound") : state;
        var authority = OperatingSystem.IsWindows() ? Path.Combine(config, "inbound") : config;
        var archive = Path.Combine(active, ProxyServerStore.ReceiptFile);
        var seal = Path.Combine(authority, ProxyServerStore.ReceiptSeal);
        Reject(archive, "private-receipts", "proxy.inbound", true);
        Reject(seal, "private-seal", "proxy.inbound");
        byte[] bytes = [.. ProxyServerStore.ReceiptHeader, .. RandomNumberGenerator.GetBytes(128)];
        File.WriteAllBytes(archive, bytes);
        File.WriteAllBytes(seal, SHA256.HashData(bytes));
        checkCli(true);
        var first = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        bytes[^1] ^= 1;
        File.WriteAllBytes(archive, bytes);
        checkCli(false);
        File.WriteAllBytes(seal, SHA256.HashData(bytes));
        var second = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(first.CanExecute && second.CanExecute && first.PlanRevision != second.PlanRevision,
            "Platform purge ignored encrypted receipt changes.");
        File.Delete(archive);
        File.Delete(seal);
        Console.WriteLine("PASS platform purge binds both receipt files and refuses incomplete, changed or pending inbound retirement.");

        File.WriteAllText(Path.Combine(state, "proxy-publication.lock"), "");
        File.WriteAllText(ledger, settled);
        var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        File.WriteAllText(ledger, settled.Replace("private-key", "private-new"));
        var after = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(before.CanExecute && after.CanExecute && before.PlanRevision != after.PlanRevision
            && !JsonSerializer.Serialize(after).Contains("private-"), "Settled ledger was ignored, disclosed or blocked.");
        checkCli(true);
    }
}
