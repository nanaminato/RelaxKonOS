using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using static RelaxKonOS.Server.Firewall.FirewallReleaseDecision;

internal static class FirewallReferenceChecks
{
    internal static async Task RunAsync(string root, IConfiguration config)
    {
        var keys = Directory.CreateDirectory(Path.Combine(root, "firewall-keys"));
        FirewallReferenceLedger Open() => new(config, new TestHostEnvironment(root), DataProtectionProvider.Create(keys));
        var ledger = Open();
        var a = new FirewallConsumer(Guid.NewGuid(), "private.first");
        var b = new FirewallConsumer(Guid.NewGuid(), "private.second");
        var id = Guid.NewGuid();
        var binding = new FirewallBinding("private-host", HostPlatformKind.Windows, "private-store", "private-rule");
        var spec = new FirewallRuleSpec("allow", "in", "tcp", "any", "any", "8443");
        var state = new FirewallNativeState(binding, new string('A', 64), spec, id);
        var changed = state with { Revision = new string('B', 64), Rule = spec with { Port = "9443" } };
        TestAssert.Assert((await ledger.PreviewReleaseAsync(binding, a, state, default)).Decision == Unknown,
            "Native discovery implied ownership");
        try
        {
            await ledger.RecordAsync(id, a, null, state with { CreationWitness = null }, default);
            throw new Exception("Missing native creation witness accepted");
        }
        catch (InvalidDataException) { }
        try
        {
            await ledger.RecordAsync(id, a, changed, state, default);
            throw new Exception("Adopted a modified external rule");
        }
        catch (InvalidDataException) { }
        TestAssert.Assert(await ledger.RecordAsync(id, a, null, state, default) &&
            !await ledger.RecordAsync(Guid.NewGuid(), b, state, state, default), "Creation evidence replaced");
        var entry = await Open().ReadAsync(binding, default) ?? throw new Exception("Lost firewall receipt");
        var preview = await ledger.PreviewReleaseAsync(binding, a, state, default);
        TestAssert.Assert(preview.Decision == ReviewRemoval && entry.Generation == 0 &&
            (await Open().ReadAsync(binding, default))!.Generation == 0, "Preview changed persistent state");
        var revision = FirewallReferenceLedger.Revision(entry);
        TestAssert.Assert(!await ledger.AddReferenceAsync(b, changed, revision, default) &&
            await Open().AddReferenceAsync(b, state, revision, default) &&
            !await ledger.AddReferenceAsync(b, state, revision, default) &&
            await ledger.ReleaseAsync(binding, a, state, preview, default) == null, "Stale release or drifted acquisition succeeded");
        var shared = await ledger.PreviewReleaseAsync(binding, a, state, default);
        TestAssert.Assert(shared is { Decision: Shared, Remaining: 1 } &&
            await ledger.ReleaseAsync(binding, a, state, shared, default) != null &&
            await ledger.ReleaseAsync(binding, a, state, shared, default) == null &&
            (await Open().PreviewReleaseAsync(binding, a, state, default)).Decision == NotReferenced,
            "Shared rule became a removal candidate or double release succeeded");
        var last = await ledger.PreviewReleaseAsync(binding, b, state, default);
        TestAssert.Assert(last.Decision == ReviewRemoval &&
            await ledger.ReleaseAsync(binding, b, changed, last, default) == null, "Late external change ignored");
        var drift = await ledger.PreviewReleaseAsync(binding, b, changed, default);
        var released = await ledger.ReleaseAsync(binding, b, changed, drift, default);
        TestAssert.Assert(released is { Decision: Drifted, Remaining: 0 } &&
            !await Open().CanReviewRemovalAsync(state, released.Revision!, default), "Drifted rule regained ownership");

        foreach (var reuse in new[] { true, false })
        {
            var receipt = Guid.NewGuid();
            var key = binding with { NativeIdentity = "private-other-" + reuse };
            var current = state with { Binding = key, CreationWitness = reuse ? null : receipt };
            TestAssert.Assert(await ledger.RecordAsync(receipt, b, reuse ? current : null, current, default), "Receipt insert failed");
            var plan = await ledger.PreviewReleaseAsync(key, b, current, default);
            var final = await ledger.ReleaseAsync(key, b, current, plan, default);
            TestAssert.Assert(final != null && final.Decision == (reuse ? Reused : ReviewRemoval) &&
                await Open().CanReviewRemovalAsync(current, final.Revision!, default) == !reuse &&
                !await ledger.CanReviewRemovalAsync(current with { CreationWitness = Guid.NewGuid() }, final.Revision!, default) &&
                !await ledger.CanReviewRemovalAsync(current with { Revision = changed.Revision }, final.Revision!, default) &&
                !await ledger.CanReviewRemovalAsync(current, plan.Revision!, default),
                "External reuse, replacement or stale revision acquired cleanup rights");
            var applicants = new[] { a, b };
            var attempts = await Task.WhenAll(applicants.Select(owner =>
                Task.Run(() => Open().AddReferenceAsync(owner, current, final!.Revision!, default))));
            TestAssert.Assert(attempts.Count(success => success) == 1 &&
                !await ledger.CanReviewRemovalAsync(current, final!.Revision!, default) &&
                (await Open().ReadAsync(key, default))!.Consumers.Length == 1, "Concurrent acquisition lost an update");
        }

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = config["Storage:DatabasePath"], Pooling = false }.ToString());
        await db.OpenAsync();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT protected_record FROM firewall_rule_responsibilities WHERE receipt_id=$id";
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        var bytes = (byte[])(await command.ExecuteScalarAsync())!;
        TestAssert.Assert(!Encoding.UTF8.GetString(bytes).Contains("private"), "Native evidence stored as cleartext");
        bytes[^1] ^= 1;
        command.CommandText = "UPDATE firewall_rule_responsibilities SET protected_record=$bytes WHERE receipt_id=$id";
        command.Parameters.AddWithValue("$bytes", bytes);
        await command.ExecuteNonQueryAsync();
        try { await Open().ReadAsync(binding, default); throw new Exception("Damaged evidence silently lost"); }
        catch (CryptographicException) { }
        await FirewallRuleReviewChecks.CheckLedgerAsync(ledger, keys);
        Console.WriteLine("PASS Firewall ownership witness, shared release, external reuse, drift and protected restart.");
    }
}
