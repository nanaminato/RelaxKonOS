internal static class ProxyLifecycleScopeChecks
{
    internal static async Task RunAsync()
    {
        var count = 0;
        void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine($"PASS PROXY SCOPE {++count}: {label}"); }
        for (var index = 0; index < 6; index++)
        {
            var root = Path.Combine(Path.GetTempPath(), "proxy-lifecycle-scope-" + Guid.NewGuid().ToString("N"));
            var paths = new TestProxyPaths(root); var state = new State();
            var services = new ServiceCollection(); services.AddLogging(); services.AddSingleton<IProxyPlatformPaths>(paths);
            services.AddSingleton<IProxyWorkLeaseSource, TestProxyWorkLeases>(); services.AddSingleton<ProxyOperationStore>(); services.AddSingleton<ProxyAuditStore>(); services.AddScoped<ProxyLifecycleOperations>();
            services.AddScoped<IProxyLifecycleService>(_ => Create<IProxyLifecycleService>(state));
            services.AddScoped<IProxyTunSafetyService>(_ => Create<IProxyTunSafetyService>(state));
            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var operations = provider.GetRequiredService<ProxyOperationStore>();
            try
            {
                var id = Guid.NewGuid();
                var address = IPAddress.Parse("192.0.2.17");
                using var request = new CancellationTokenSource();
                Check(state.Created == 0, "Root queues do not construct lifecycle or TUN execution graphs");
                var user = Guid.NewGuid();
                var workspace = Guid.NewGuid();
                async Task Refused(Guid subject, Guid space, Guid profile, bool allowed, string expected)
                {
                    try
                    {
                        await EnqueueAsync(provider, index, profile, address, subject, space, allowed, default);
                        throw new Exception("Unexpected queue admission");
                    }
                    catch (ProxyOperationValidationException ex) when (ex.ProblemCode == expected) { }
                }
                await Refused(user, workspace, id, false, ProxyProblemCodes.PermissionDenied);
                Check(state.Created == 0, "Denied admission does not construct execution services");
                var (accepted, acceptance) = await EnqueueAsync(provider, index, id, address, user, workspace, true, request.Token);
                request.Cancel(); await state.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(state.Created == 1 && !state.Token.CanBeCanceled && state.Disposed == 0,
                    "Accepted lifecycle/TUN work outlives its HTTP scope and cancellation");
                for (var retry = 0; retry < 10 && acceptance.IsAlive; retry++)
                { await Task.Delay(20); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
                Check(!acceptance.IsAlive, "In-flight lifecycle/TUN work does not retain the request acceptance object");
                if (index == 3) Check(state.Profile == id && state.Address!.Equals(address) && !ReferenceEquals(state.Address, address),
                    "TUN activation owns a value copy of the Server-observed management address");
                await Refused(user, workspace, id, false, ProxyProblemCodes.PermissionDenied);
                await Refused(Guid.NewGuid(), workspace, id, true, ProxyProblemCodes.IdempotencyConflict);
                await Refused(user, Guid.NewGuid(), id, true, ProxyProblemCodes.IdempotencyConflict);
                if (index == 3)
                    await Refused(user, workspace, Guid.NewGuid(), true, ProxyProblemCodes.IdempotencyConflict);
                var (replay, _) = await EnqueueAsync(provider, index, id, IPAddress.Loopback, user, workspace, true, default);
                Check(accepted.OperationId == replay.OperationId && state.Created == 1,
                    "Only an authorized matching owner and target can replay without a second dispatch");
                state.Release.TrySetResult(); await state.Disposing.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var stop = operations.StopAsync(default);
                Check(!stop.IsCompleted && (await operations.GetAsync(accepted.OperationId, default))!.State == ProxyOperationState.Running,
                    "Lifecycle/TUN terminal success and host drain wait for scope cleanup");
                state.ReleaseDisposal.TrySetResult(); await stop.WaitAsync(TimeSpan.FromSeconds(5));
                Check(state.Disposed == 1 && (await operations.GetAsync(accepted.OperationId, default))!.State == ProxyOperationState.Succeeded,
                    "Independent lifecycle/TUN scope finishes audit, disposal and terminal persistence");
                for (var retry = 0; retry < 10 && state.Instance!.IsAlive; retry++)
                { await Task.Delay(20); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
                Check(!state.Instance!.IsAlive, "Completed lifecycle/TUN facades are not retained by the root queue or ledger");
            }
            finally
            {
                state.Release.TrySetResult(); state.ReleaseDisposal.TrySetResult();
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
        Console.WriteLine($"Proxy lifecycle/TUN scope checks passed: {count}");
    }
    private static async Task<(ProxyOperationDto Operation, WeakReference Acceptance)> EnqueueAsync(
        IServiceProvider provider, int index, Guid id, IPAddress address, Guid user, Guid workspace, bool allowed, CancellationToken ct)
    {
        await using var scope = provider.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<ProxyLifecycleOperations>();
        var acceptance = new WeakReference(queue);
        var operation = index < 3
            ? await queue.EnqueueLifecycleAsync("once", (ProxyLifecycleAction)index, user, workspace, () => Task.FromResult(allowed), ct)
            : await queue.EnqueueTunAsync("once", (ProxyTunOperation)(index - 3), id, address, user, workspace, () => Task.FromResult(allowed), ct);
        return (operation, acceptance);
    }
    private static T Create<T>(State state) where T : class
    {
        var instance = DispatchProxy.Create<T, Execution>(); var stub = (Execution)(object)instance;
        stub.State = state; state.Created++; state.Instance = new(instance); return instance;
    }
    private sealed class State
    {
        public int Created, Disposed;
        public WeakReference? Instance;
        public Guid Profile;
        public IPAddress? Address;
        public CancellationToken Token;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously),
            Disposing = new(TaskCreationOptions.RunContinuationsAsynchronously), ReleaseDisposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    public class Execution : DispatchProxy, IAsyncDisposable
    {
        private State state = null!;
        internal object State { set => state = (State)value; }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            state.Token = (CancellationToken)arguments![^1]!;
            if (method!.Name == "EnableAsync") { state.Profile = (Guid)arguments[0]!; state.Address = (IPAddress?)arguments[1]; }
            return RunAsync();
        }
        private async Task<string?> RunAsync() { state.Started.TrySetResult(); await state.Release.Task; return null; }
        public async ValueTask DisposeAsync()
        { state.Disposing.TrySetResult(); await state.ReleaseDisposal.Task; state.Disposed++; }
    }
}
