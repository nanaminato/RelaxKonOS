internal sealed class IndependentManagedRuntimeTransport : IPrivilegedOperationTransport
{
    private readonly Dictionary<string, ManagedProcessSnapshot> _states = new();
    public int Starts { get; private set; }
    public int Stops { get; private set; }
    public Action? OnDispatch { get; set; }
    public ManagedProcessSnapshot FrpsState => _states.GetValueOrDefault("frps") ?? new(false, FrpcLoginState.Unknown, null, []);
    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct = default)
    {
        var runtime = request.ManagedRuntime ?? throw new InvalidOperationException();
        if (runtime.Action == ManagedRuntimeAction.Start) Starts++;
        if (runtime.Action == ManagedRuntimeAction.Stop) Stops++;
        if (runtime.Action is ManagedRuntimeAction.Start or ManagedRuntimeAction.Stop) OnDispatch?.Invoke();
        ct.ThrowIfCancellationRequested();
        var key = runtime.Runtime == ManagedRuntime.Frps ? "frps" : runtime.ProfileId?.ToString("N") ?? "runtime";
        if (runtime.Action == ManagedRuntimeAction.Start)
            _states[key] = new(true, FrpcLoginState.Connected, DateTimeOffset.UtcNow, [new(DateTimeOffset.UtcNow, "information", "FRP connected.")], runtime.AppliedIdentity);
        if (runtime.Action == ManagedRuntimeAction.Stop) _states.Remove(key);
        if (runtime.Action == ManagedRuntimeAction.Uninstall) _states.Clear();
        return Task.FromResult(new PrivilegedOperationResult(true, ComponentProcess: _states.GetValueOrDefault(key) ?? new(false, FrpcLoginState.Unknown, null, [])));
    }
}
