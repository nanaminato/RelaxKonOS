using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Privileged;

internal sealed class FirewallGuardChecks : IPrivilegedOperationTransport
{
    private Guid? id = Guid.NewGuid();
    private int calls;
    private bool windows = true;
    private string before = "allow";
    private string after = "deny";

    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        calls++;
        TestAssert.Assert(request.Operation == (windows ? PrivilegedOperationKind.FirewallWindowsGuard :
            PrivilegedOperationKind.FirewallUfwGuard) && request.FirewallGuard == new FirewallGuardRequest("inspect"),
            "Guard inspection exposed a rule or selected the wrong platform");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            WindowsId = id, Source = "192.0.2.2", Port = "48585", Before = before, After = after,
            Selector = new string('1', 64), Native = new string('2', 64), Expected = new string('3', 64),
            References = new string('4', 64), Management = new string('5', 64), Console = new string('6', 64),
            Recovery = new string('7', 64), Expires = DateTimeOffset.UtcNow.AddMinutes(2)
        });
        return Task.FromResult(new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(bytes)));
    }

    internal static async Task RunAsync(FirewallReadGrant linux)
    {
        var grant = linux with { Platform = HostPlatformKind.Windows };
        var ledger = new FirewallReferenceLedger(new ConfigurationBuilder().Build(), new TestHostEnvironment(Path.GetTempPath()),
            new EphemeralDataProtectionProvider());
        var transport = new FirewallGuardChecks();
        var host = new FirewallGuardHost(transport, ledger, true, false, true);
        string Ref(Guid? id) => FirewallRuleObservation.WindowsLocalRef(grant, "RelaxKonOS-Rule-" + id!.Value.ToString("N"));
        var intent = new FirewallRuleChange(FirewallRuleChangeKind.Update, new string('A', 64), Ref(transport.id),
            new string('B', 64), new("deny", "in", "tcp", "192.0.2.2", "any", "48585"));
        TestAssert.Assert(await host.InspectAsync(linux, intent, default) == null &&
            await host.InspectPolicyAsync(grant, new(FirewallPolicyAction.SetEnabled, intent.ExpectedRuleSetRevision!, false),
                default) == null && transport.calls == 0, "Foreign guard request reached transport");
        var proof = await host.InspectAsync(grant, intent, default);
        TestAssert.Assert(proof?.Safety.RequiredBefore?.Action == "allow" &&
            proof.Targets.Single().Binding.PolicyScope == "PersistentStore", "Expected Windows guard binding");
        TestAssert.Assert(await host.InspectAsync(grant, intent with { RuleRef = Ref(Guid.NewGuid()) }, default) == null &&
            await host.InspectAsync(grant with { Generation = Guid.NewGuid() }, intent, default) == null &&
            await host.InspectAsync(grant, intent with { Desired = intent.Desired! with { Source = "any" } }, default) == null,
            "Another identity, connection or scope reused a Windows guard");
        var reject = intent with { Desired = intent.Desired! with { Action = "reject" } };
        transport.after = "reject";
        TestAssert.Assert(await host.InspectAsync(grant, reject, default) == null, "Windows accepted a UFW reset action");
        transport.after = "deny";
        var ufw = new FirewallGuardHost(transport, ledger, true, false, false);
        transport.windows = false;
        TestAssert.Assert(await ufw.InspectAsync(linux, intent, default) == null, "Windows proposal on UFW channel");
        transport.id = null;
        TestAssert.Assert(await ufw.InspectAsync(linux, intent, default) != null, "UFW proposal lost");
        transport.before = "reject";
        TestAssert.Assert((await ufw.InspectAsync(linux, intent, default))?.Safety.RequiredBefore?.Action == "reject",
            "UFW reset before-state lost");
        transport.before = "allow";
        transport.after = "reject";
        TestAssert.Assert(await ufw.InspectAsync(linux, reject, default) != null &&
            await ufw.InspectAsync(linux, intent, default) == null, "UFW reject and deny conflated");
        transport.before = "limit";
        TestAssert.Assert(await ufw.InspectAsync(linux, reject, default) == null, "Unsupported prior UFW action accepted");
        transport.before = "allow";
        transport.after = "deny";
        transport.windows = true;
        TestAssert.Assert(await host.InspectAsync(grant, intent, default) == null, "UFW proposal on Windows channel");
        Console.WriteLine("PASS firewall guard platform, Windows identity, generation, scope and UFW isolation.");
    }
}
