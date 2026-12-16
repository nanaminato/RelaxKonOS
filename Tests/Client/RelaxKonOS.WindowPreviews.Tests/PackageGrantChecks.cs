using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;

internal static class PackageGrantChecks
{
    private const string Capability = AppPermissions.ServerFilesRead;
    private sealed class Fixture : RelaxKonOS.AppSDK.IRemoteApplication
    {
        public ApplicationManifest Manifest { get; } = new(new("example.grant"), "Grant fixture", RequestedPermissions: [Capability]);
        public void Activate(RelaxKonOS.AppSDK.AppContext context) => throw new NotSupportedException();
    }

    internal static void Run(string parent, ApplicationManager apps)
    {
        var root = Path.Combine(parent, "grants");
        Directory.CreateDirectory(root);
        var fixture = new Fixture();
        var id = fixture.Manifest.Id;
        apps.RegisterBuiltIn(fixture);
        var path = Path.Combine(root, OperatingSystem.IsWindows() ? "app-permissions-v2.dat" : "app-permissions-v2.json");
        var store = new JsonAppPermissionManager(apps, root);
        Check(store.IsGranted(id, Capability) && !File.Exists(path), "Clean startup should use host policy without writing.");
        using var lifetime = new CancellationTokenSource();
        var context = new ExternalAppContextFactory.ContextPermissions(store, lifetime.Token);
        Check(context.IsGranted(id, Capability), "Live capability should use the host policy.");
        lifetime.Cancel();
        Check(!context.IsGranted(id, Capability) && store.IsGranted(id, Capability), "Revocation must be context-local.");
        var originalRevision = store.GetRevision(id, Capability);
        store.SetGranted(id, Capability, false);
        var deniedRevision = store.GetRevision(id, Capability);
        store.SetGranted(id, Capability, true);
        Check(originalRevision != deniedRevision && deniedRevision != store.GetRevision(id, Capability)
            && store.IsGranted(id, Capability), "A revoke and regrant must invalidate earlier observations.");
        var grantedRevision = store.GetRevision(id, Capability);
        store.Clear(id);
        Check(grantedRevision != store.GetRevision(id, Capability), "Clearing permissions invalidates the application.");
        store.SetGranted(id, Capability, false);
        store = new JsonAppPermissionManager(apps, root);
        store.AllowSession(id, Capability, TimeSpan.FromMinutes(1));
        Check(!store.StoreUnavailable && !store.IsGranted(id, Capability), "A session cannot bypass a durable denial.");
        File.Move(path, path + ".saved");
        Directory.CreateDirectory(path);
        var beforeFailedSave = store.GetRevision(id, Capability);
        try { store.SetGranted(id, Capability, true); throw new Exception("Unexpected write."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Check(!store.IsGranted(id, Capability) && beforeFailedSave == store.GetRevision(id, Capability), "Failed save published a grant or revision.");
        Directory.Delete(path);
        foreach (var bad in new[] { "", "{", "{\"PermissionModelVersion\":2,\"Grants\":[null]}" })
        {
            File.WriteAllText(path, bad);
            store = new JsonAppPermissionManager(apps, root);
            Check(store.StoreUnavailable && !store.IsGranted(id, Capability), "Corruption restored implicit access.");
            try { store.SetGranted(id, Capability, true); throw new Exception("Unexpected repair."); }
            catch (InvalidOperationException error) when (error.Message == "app.permissions.store.unavailable") { }
            Check(File.ReadAllText(path) == bad, "Corrupt grant document overwritten.");
        }
        Console.WriteLine("PASS: Durable denial, failed save and unreadable permission store isolation.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
