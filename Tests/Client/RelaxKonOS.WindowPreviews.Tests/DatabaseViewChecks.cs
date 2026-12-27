using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.Databases;
using RelaxKonOS.App.Databases.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

internal sealed class DatabaseViewChecks : IServerDatabaseObservation
{
    private DatabaseObservationWorkspace? current;
    private bool denyObjects, partialObjects;

    public Task<DatabaseObservationWorkspace> ObserveAsync(DatabaseEngineKind engine, CancellationToken ct)
    {
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("database.test", ObservationSourceStatus.Succeeded, [])]);
        var normal = new DatabaseInstanceItem(new('A', 128), engine, DatabaseInstanceSource.NativeService,
            engine == DatabaseEngineKind.PostgreSql ? "PostgreSQL 16 main" : "MySQL 8.0", "16.4",
            DatabaseServiceState.Running, DatabaseConnectionState.NotTested, DatabaseCredentialState.Available,
            DatabaseMaintenanceEvidence.Verified, DatabaseBackupState.Scheduled, new('B', 64),
            new("database.testConnection", ActionAvailability.Allowed, null),
            new("database.observeObjects", ActionAvailability.Allowed, null),
            new("database.maintenance", ActionAvailability.RequiresConfirmation, "confirm"), Guid.NewGuid());
        var locked = normal with
        {
            InstanceRef = new('C', 128),
            Source = DatabaseInstanceSource.ExplicitRemote,
            DisplayName = "Remote DB",
            CredentialState = DatabaseCredentialState.KeyUnavailable, CredentialRef = null,
            MaintenanceEvidence = DatabaseMaintenanceEvidence.None,
            TestConnection = new("database.testConnection", ActionAvailability.Denied, "database.keyUnavailable"),
            ObserveObjects = new("database.observeObjects", ActionAvailability.Denied, "database.keyUnavailable"),
            Maintenance = new("database.maintenance", ActionAvailability.Denied, "database.externalInstance")
        };
        current = new(engine, new(summary, [normal, locked]));
        return Task.FromResult(current);
    }

    public bool IsCurrent(DatabaseObservationWorkspace workspace) => ReferenceEquals(current, workspace);
    public bool CanTestConnection(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance) =>
        IsCurrent(workspace) && instance.TestConnection.Availability == ActionAvailability.Allowed;

    public Task<DatabaseConnectionTestResult> TestConnectionAsync(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance,
        Guid credentialRef, CancellationToken ct) =>
        credentialRef != instance.CredentialRef ? throw new Exception("Unbound credential") :
        Task.FromResult(new DatabaseConnectionTestResult(instance.InstanceRef, new('D', 128),
            DatabaseConnectionState.Verified, instance.Version, true));

    public Task<DatabaseObjectObservation> ObserveObjectsAsync(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance,
        DatabaseConnectionTestResult connection, Guid credentialRef, string? parentRef, CancellationToken ct)
    {
        var status = denyObjects ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded;
        var issues = denyObjects ? new[] { new ObservationIssue("database.objects", "database.queryDenied", true) } :
            partialObjects ? [new ObservationIssue("database.objects", "database.truncated", false)] : [];
        var items = denyObjects ? Array.Empty<DatabaseObjectItem>() : [new DatabaseObjectItem(new('E', 64), "database", "app_prod", "app")];
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("database.objects", status, issues)]);
        return Task.FromResult(new DatabaseObjectObservation(instance.InstanceRef, connection.ConnectionRef!, new(summary, items)));
    }

    internal static void Run(ShellSettings settings, ISystemLanguage language)
    {
        var saved = settings.Language;
        var client = new DatabaseViewChecks();
        using var vm = new DatabaseObservationViewModel(client, language);
        var view = new DatabaseObservationView { DataContext = vm };
        var window = new Window { Content = view, Width = 340, Height = 520 };
        window.Show();
        try
        {
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                vm.RefreshCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (vm.Instance != null || vm.Instances.Count != 2 || vm.HasConnection)
                    throw new Exception("Implicit database instance selection");

                // KeyUnavailable instance blocks connection and displays explicit notice
                vm.Instance = vm.Instances[1];
                Dispatcher.UIThread.RunJobs();
                if (vm.CanTestConnection || vm.CredentialSummary != vm.Labels("database.native.keyUnavailable"))
                    throw new Exception("KeyUnavailable notice missing");

                // Normal instance: test connection -> observe objects -> queryDenied not masked as empty
                vm.Instance = vm.Instances[0];
                Dispatcher.UIThread.RunJobs();
                var button = view.FindControl<Button>("TestConnection")!;
                if (!button.IsEffectivelyEnabled || button.Command != vm.TestConnectionCommand)
                    throw new Exception("Database test button not wired");
                button.Command.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (!vm.HasConnection || !vm.CanObserveObjects) throw new Exception("Connection test did not enable object observation");

                client.denyObjects = false;
                vm.ObserveObjectsCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (vm.Objects.Count != 1) throw new Exception("Expected observed database object");

                client.partialObjects = true;
                vm.ObserveObjectsCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (vm.Objects.Count != 1 || vm.ObjectsStatus != vm.Labels("database.native.objectsPartial", 1))
                    throw new Exception("Truncated object list mislabeled");
                client.partialObjects = false;
                client.denyObjects = true;
                vm.ObserveObjectsCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                if (vm.Objects.Count != 0 || vm.ObjectsStatus != vm.Labels("database.native.objectsDenied"))
                    throw new Exception("Denied object query masked as confirmed empty");

                // Switching instance immediately drops connection & cached objects
                vm.Instance = vm.Instances[1];
                Dispatcher.UIThread.RunJobs();
                if (vm.HasConnection || vm.Objects.Count != 0) throw new Exception("Stale connection retained across instance switch");
            }

            // Switching engine clears workspace; revoking scope clears selection
            vm.Engine = DatabaseEngineKind.MySql;
            Dispatcher.UIThread.RunJobs();
            if (vm.Instances.Count != 0 || vm.HasSelection) throw new Exception("Engine switch retained old instances");

            vm.RefreshCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            vm.Instance = vm.Instances[0];
            client.current = null;
            vm.CheckScope();
            if (vm.HasSelection || vm.Instances.Count != 0) throw new Exception("Revoked database scope retained");

            Console.WriteLine("PASS database narrow UI, three languages, KeyUnavailable notice, queryDenied distinction and instance/scope clearing.");
        }
        finally { window.Close(); settings.Language = saved; }
    }
}
