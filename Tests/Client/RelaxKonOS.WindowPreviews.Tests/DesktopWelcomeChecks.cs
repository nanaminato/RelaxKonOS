using RelaxKonOS.Client.Services;
using RelaxKonOS.Shell;

internal static class DesktopWelcomeChecks
{
    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("desktop-welcome-");
        try { await VerifyAsync(root); }
        finally { root.Delete(recursive: true); }
    }

    private static async Task VerifyAsync(DirectoryInfo root)
    {
        var store = new DesktopWelcomePreferenceStore(root.FullName);
        var login = new WelcomeLogin("https://example.test/Case", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var scope = new WelcomeScope(login.ServiceId, Guid.NewGuid(), login.User, login.Device);
        var other = scope with { ServiceId = scope.ServiceId.ToLowerInvariant() };
        var path = Path.Combine(root.FullName, "desktop-welcome.json");
        Task<WelcomeScope?> Resolve() => Task.FromResult<WelcomeScope?>(scope);
        Check(store.Read(scope) == WelcomeMarker.Missing && !File.Exists(path));
        Check(store.MarkCompleted(other) == WelcomeMarker.Completed);
        foreach (var remote in new[] { true, false })
        foreach (var local in new[] { true, false })
        {
            if (local) store.MarkCompleted(scope);
            else store.ClearCurrent(scope);
            var before = File.ReadAllBytes(path);
            var flow = new DesktopSetupFlow(store);
            var shown = 0;
            Task<DesktopSetupResult> Show(WelcomeScope _)
            {
                shown++;
                return Task.FromResult(DesktopSetupResult.Cancelled);
            }
            await flow.RunAsync(login, () => true, () => remote, Resolve, Show, false);
            await flow.RunAsync(login, () => true, () => remote, Resolve, Show, false);
            Check(shown == (remote || local ? 0 : 1));
            await flow.RunAsync(login, () => true, () => remote, Resolve, Show, true);
            Check(shown == (remote || local ? 1 : 2) && File.ReadAllBytes(path).SequenceEqual(before));
        }
        var setup = new DesktopSetupFlow(store);
        var pending = new TaskCompletionSource<DesktopSetupResult>();
        var active = true;
        var late = setup.RunAsync(login, () => active, () => false, Resolve, _ => pending.Task, false);
        Check(!late.IsCompleted);
        await setup.RunAsync(login, () => active, () => false, Resolve, _ => throw new Exception("Duplicate dialog"), false);
        active = false;
        pending.SetResult(DesktopSetupResult.Skipped);
        Check(await late == DesktopSetupResult.Cancelled && store.Read(scope) == WelcomeMarker.Missing);
        foreach (var result in new[] { DesktopSetupResult.Saved, DesktopSetupResult.Skipped })
        {
            var current = new DesktopSetupFlow(store);
            Check(await current.RunAsync(login, () => true, () => false, Resolve, _ => Task.FromResult(result), false) == result);
            Check(store.Read(scope) == (result == DesktopSetupResult.Skipped ? WelcomeMarker.Completed : WelcomeMarker.Missing));
        }
        Check(store.ClearCurrent(scope) == WelcomeMarker.Missing && store.Read(other) == WelcomeMarker.Completed);
        var calls = 0;
        Task<WelcomeScope?> ChangedInstance() => Task.FromResult<WelcomeScope?>(calls++ == 0 ? scope :
            scope with { ServerInstanceId = Guid.NewGuid() });
        Check(await new DesktopSetupFlow(store).RunAsync(login, () => true, () => false, ChangedInstance,
            _ => Task.FromResult(DesktopSetupResult.Skipped), false) == DesktopSetupResult.Cancelled);
        Check(store.Read(scope) == WelcomeMarker.Missing);
        Check(store.MarkCompleted(scope with { ServerInstanceId = Guid.Empty }) == WelcomeMarker.SessionOnly);
        var scopes = Enumerable.Range(0, 12).Select(_ => scope with { UserId = Guid.NewGuid() }).ToArray();
        await Task.WhenAll(scopes.Select(item => Task.Run(() => new DesktopWelcomePreferenceStore(root.FullName).MarkCompleted(item))));
        Check(scopes.All(item => store.Read(item) == WelcomeMarker.Completed));
        File.WriteAllText(path, "{broken");
        Check(store.MarkCompleted(scope) == WelcomeMarker.Unavailable && store.ClearCurrent(other) == WelcomeMarker.Unavailable
            && File.ReadAllText(path) == "{broken");
        Console.WriteLine("PASS: Welcome marker matrix, cancellation, stale receipts, session-only and isolated writes.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Welcome flow assertion failed at line {line}.");
    }
}
