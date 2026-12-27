using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.App.Databases;

public sealed record DatabaseInstanceRow(DatabaseInstanceItem Item, string Title);

public sealed partial class DatabaseObservationViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IServerDatabaseObservation client;
    private readonly ISystemLanguage language;
    private readonly CancellationTokenSource lifetime = new();
    private DatabaseEngineKind engine = DatabaseEngineKind.PostgreSql;
    private DatabaseObservationWorkspace? workspace;
    private DatabaseInstanceRow? instance;
    private DatabaseConnectionTestResult? connection;
    private Guid activeCredentialRef;
    private DatabaseObjectObservation? objectObservation;
    private bool busy, disposed;
    private string? notice;

    public event PropertyChangedEventHandler? PropertyChanged;

    public DatabaseObservationViewModel(IServerDatabaseObservation client, ISystemLanguage language)
    {
        this.client = client;
        this.language = language;
        language.LanguageChanged += OnLanguageChanged;
    }

    public string Labels(string key, params object[] args)
    {
        var template = DatabaseLocalization.Resolve(language, key, key);
        return args.Length == 0 ? template : string.Format(template, args);
    }

    private string Text(string key, params object[] args) => Labels("database.native." + key, args);

    public IReadOnlyList<DatabaseEngineKind> Engines { get; } = [DatabaseEngineKind.PostgreSql, DatabaseEngineKind.MySql];
    public IReadOnlyList<DatabaseInstanceRow> Instances { get; private set; } = [];
    public IReadOnlyList<DatabaseObjectItem> Objects => objectObservation?.Objects.Items ?? [];
    public bool Ready => !disposed && !busy;
    public bool HasSelection => instance != null;
    public bool HasConnection => connection is { State: DatabaseConnectionState.Verified, ConnectionRef: not null };
    public bool CanTestConnection => Ready && workspace != null && instance?.Item.CredentialRef != null && client.CanTestConnection(workspace, instance.Item);
    public bool CanObserveObjects => Ready && workspace != null && instance != null && HasConnection && activeCredentialRef != Guid.Empty;

    public string TitleText => Text("title");
    public string RefreshText => Text("refresh");
    public string EngineLabel => Text("engine");
    public string InstancesLabel => Text("instances");
    public string TestButtonText => Text("test");
    public string ObjectsButtonText => Text("objects");
    public string Notice => busy ? Text("loading") : notice == null ? "" : Text(notice);

    public string Coverage => workspace?.Instances?.Summary.Outcome switch
    {
        ObservationOutcome.Complete => Instances.Count == 0 ? Text("empty") : Text("count", Instances.Count),
        ObservationOutcome.Partial => Text("partial", Instances.Count),
        _ => workspace == null ? "" : Text("unavailable")
    };

    public string ServiceSummary => instance == null ? "" : Text("service", instance.Item.ServiceState);
    public string ConnectionSummary => instance == null ? "" : Text("connection", connection?.State ?? instance.Item.ConnectionState);
    public string CredentialSummary => instance == null ? "" :
        instance.Item.CredentialState == DatabaseCredentialState.KeyUnavailable
            ? Text("keyUnavailable")
            : Text("credential", instance.Item.CredentialState);
    public string MaintenanceSummary => instance == null ? "" : Text("maintenance", instance.Item.MaintenanceEvidence);
    public string BackupSummary => instance == null ? "" : Text("backup", instance.Item.BackupState);
    public string ObjectsStatus => objectObservation == null ? "" :
        objectObservation.Objects.Summary.Outcome switch
        {
            ObservationOutcome.Complete => Objects.Count == 0 ? Text("objectsEmpty") : $"{Objects.Count}",
            ObservationOutcome.Partial => Text("objectsPartial", Objects.Count),
            _ => Text("objectsDenied")
        };

    public DatabaseEngineKind Engine
    {
        get => engine;
        set
        {
            if (!Ready || engine == value || !Enum.IsDefined(value)) return;
            engine = value;
            Clear();
            notice = null;
            NotifyAll();
        }
    }

    public DatabaseInstanceRow? Instance
    {
        get => instance;
        set
        {
            if (!Ready || ReferenceEquals(value, instance) || value != null && !Instances.Any(x => ReferenceEquals(x, value))) return;
            instance = value;
            connection = null;
            activeCredentialRef = Guid.Empty;
            objectObservation = null;
            NotifyAll();
        }
    }

    private void Clear()
    {
        workspace = null;
        instance = null;
        connection = null;
        activeCredentialRef = Guid.Empty;
        objectObservation = null;
        Instances = [];
    }

    private static bool ExpectedFailure(Exception error) => error is OperationCanceledException or UnauthorizedAccessException or
        InvalidOperationException or HttpRequestException or IOException or System.Text.Json.JsonException or TimeoutException;

    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private void Rebuild()
    {
        Instances = workspace?.Instances?.Items.Select(item =>
            new DatabaseInstanceRow(item, $"{item.DisplayName} ({item.Source})")).ToArray() ?? [];
        instance = null;
        connection = null;
        activeCredentialRef = Guid.Empty;
        objectObservation = null;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!Ready) return;
        Clear();
        busy = true;
        notice = null;
        NotifyAll();
        try
        {
            var next = await client.ObserveAsync(engine, lifetime.Token);
            if (disposed) return;
            if (!client.IsCurrent(next)) throw new InvalidOperationException();
            workspace = next;
            Rebuild();
        }
        catch (Exception e) when (ExpectedFailure(e)) { Clear(); notice = "reload"; }
        finally { busy = false; NotifyAll(); }
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (!CanTestConnection || workspace == null || instance?.Item.CredentialRef is not Guid credentialRef) return;
        var snapshot = workspace;
        var target = instance.Item;
        busy = true;
        connection = null;
        objectObservation = null;
        activeCredentialRef = Guid.Empty;
        NotifyAll();
        try
        {
            var result = await client.TestConnectionAsync(snapshot, target, credentialRef, lifetime.Token);
            if (disposed || workspace != snapshot || !client.IsCurrent(snapshot))
                throw new InvalidOperationException();
            connection = result;
            if (result.State == DatabaseConnectionState.Verified && result.ConnectionRef != null)
                activeCredentialRef = credentialRef;
        }
        catch (Exception e) when (ExpectedFailure(e)) { Clear(); notice = "reload"; }
        finally { busy = false; NotifyAll(); }
    }

    [RelayCommand]
    private async Task ObserveObjectsAsync()
    {
        if (!CanObserveObjects || workspace == null || instance == null || connection == null) return;
        var snapshot = workspace;
        var target = instance.Item;
        var link = connection;
        var cred = activeCredentialRef;
        busy = true;
        objectObservation = null;
        NotifyAll();
        try
        {
            var result = await client.ObserveObjectsAsync(snapshot, target, link, cred, null, lifetime.Token);
            if (disposed || workspace != snapshot || !client.IsCurrent(snapshot))
                throw new InvalidOperationException();
            objectObservation = result;
        }
        catch (Exception e) when (ExpectedFailure(e)) { Clear(); notice = "reload"; }
        finally { busy = false; NotifyAll(); }
    }

    public void CheckScope()
    {
        if (workspace != null && !client.IsCurrent(workspace))
        {
            Clear();
            notice = "reload";
            NotifyAll();
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!disposed) NotifyAll();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        language.LanguageChanged -= OnLanguageChanged;
        lifetime.Cancel();
        lifetime.Dispose();
        Clear();
        NotifyAll();
    }
}
