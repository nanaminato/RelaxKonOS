using RelaxKonOS.ServerModule.Firewall.Contracts;

internal static class FirewallReadChecks
{
    internal static async Task RunAsync()
    {
        await UfwObservationChecks.RunAsync();
        var transport = new Transport();
        await using var execution = new CollectibleFirewallExecution(new(HostPlatformKind.Linux, new FirewallHostOperations(transport)));
        var unavailable = await execution.Module.ObserveUfwAsync(default);
        TestAssert.Assert(unavailable.Coverage == UfwCoverage.Unavailable && unavailable.Evidence == null,
            "Failed UFW status was reported as an authoritative empty list.");
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("Status: inactive\n")));
        var inactive = await execution.Module.ObserveUfwAsync(default);
        TestAssert.Assert(inactive.Coverage == UfwCoverage.Inactive && inactive.Evidence == null && transport.Calls == 2,
            "Inactive UFW must not trigger enumeration or yield a write revision.");
        var names = Enum.GetNames<PrivilegedOperationKind>().Where(name => name.StartsWith("Firewall", StringComparison.Ordinal));
        TestAssert.Assert(names.ToHashSet().SetEquals(["FirewallObserveWindowsRules", "FirewallUfwStatus", "FirewallUfwGuard", "FirewallWindowsGuard"])
            && Enum.GetValues<FirewallHostOperation>().Length == 2
            && Enumerable.Range((int)PrivilegedOperationKind.HostEnvironmentApply + 1, 13).All(slot =>
                slot == (int)PrivilegedOperationKind.FirewallUfwStatus || !Enum.IsDefined((PrivilegedOperationKind)slot)),
            "A retired firewall command is still dispatchable or its numeric slot was reassigned.");
        Console.WriteLine("Firewall read-only IPC, failure and inactive checks passed.");
    }
    private sealed class Transport : IPrivilegedOperationTransport
    {
        internal int Calls;
        internal PrivilegedOperationResult Result = new(false, ProblemCode: PrivilegedProblemCode.AccessDenied);
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }
}
