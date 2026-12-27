using RelaxKonOS.App.Databases;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Databases;

internal static class DatabaseLiveChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, ISystemLanguage language, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.database");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerDatabasesRead);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"database-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(session));
        var capability = new ServerDatabaseObservationCapability(app, permissions, connection, http, ct);
        using var vm = new DatabaseObservationViewModel(capability, language);
        foreach (var engine in new[] { DatabaseEngineKind.PostgreSql, DatabaseEngineKind.MySql })
        {
            vm.Engine = engine;
            if (vm.HasConnection || vm.HasSelection || vm.Objects.Count != 0) throw new InvalidDataException();
            await vm.RefreshCommand.ExecuteAsync(null);
            var target = vm.Instances.Single(row => row.Item.Source == DatabaseInstanceSource.NativeService &&
                row.Item.CredentialRef.HasValue);
            vm.Instance = vm.Instances.Single(row => row.Item.CredentialState == DatabaseCredentialState.KeyUnavailable);
            if (vm.CanTestConnection) throw new InvalidDataException();
            vm.Instance = target;
            if (!vm.CanTestConnection) throw new InvalidDataException();
            await vm.TestConnectionCommand.ExecuteAsync(null);
            if (!vm.HasConnection || !vm.CanObserveObjects) throw new InvalidDataException();
            await vm.ObserveObjectsCommand.ExecuteAsync(null);
            var expected = engine == DatabaseEngineKind.PostgreSql ? "public.acceptance" : "sample";
            if (vm.Objects.Single() is not { Kind: "table" } item || item.Name != expected)
                throw new InvalidDataException();
        }
        permissions.Granted.Clear();
        vm.CheckScope();
        if (vm.HasConnection || vm.HasSelection || vm.Objects.Count != 0) throw new InvalidDataException();
        Console.WriteLine("PASS desktop observed both native SQL catalogs and cleared results after revocation");
        return 0;
    }
}
