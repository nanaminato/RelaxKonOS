using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.App.Tunnels;

public sealed partial class ManagedFrpsDiagnostics : TunnelObservableObject, IDisposable
{
    private readonly IServerTunnels _client;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationTokenRegistration _registration;
    private IReadOnlyList<TunnelAuditEntryDto> _audit = [];
    [ObservableProperty] private string _logsText = "";
    [ObservableProperty] private TunnelMessage _logsStatus;
    [ObservableProperty] private TunnelMessage _auditStatus;
    public string AuditText => string.Join(Environment.NewLine, _audit.Select(FormatAudit));

    public ManagedFrpsDiagnostics(IServerTunnels client, Func<string, string> localize, CancellationToken lifetime)
        : base(localize)
    {
        _client = client;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _registration = _lifetime.Token.Register(Invalidate);
    }

    private bool IsActive => !_lifetime.IsCancellationRequested;

    [RelayCommand(CanExecute = nameof(IsActive))]
    private Task RefreshAsync()
    {
        if (!IsActive) return Task.CompletedTask;
        LogsStatus = AuditStatus = Message("tunnels.status.loading");
        return Task.WhenAll(
            LoadAsync(_client.GetManagedFrpsLogsAsync, rows => LogsText = string.Join(Environment.NewLine,
                rows.Select(x => $"{x.Timestamp.ToLocalTime():G} {x.Level}: {x.Message}")),
                status => LogsStatus = status, LogsText.Length > 0, "tunnels.logs_empty"),
            LoadAsync(_client.GetManagedFrpsAuditAsync, rows =>
            {
                _audit = rows;
                OnPropertyChanged(nameof(AuditText));
            }, status => AuditStatus = status, _audit.Count > 0, "tunnels.frps.audit_empty"));
    }

    private async Task LoadAsync<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> fetch,
        Action<IReadOnlyList<T>> display, Action<TunnelMessage> status, bool hasPrevious, string emptyKey)
    {
        try
        {
            var rows = await fetch(_lifetime.Token);
            if (!IsActive) return;
            display(rows);
            status(rows.Count == 0 ? Message(emptyKey) : Message("tunnels.logs_updated", DateTime.Now));
        }
        catch (Exception ex)
        {
            if (!IsActive) return;
            var problem = Problem(ex);
            status(hasPrevious ? Message("tunnels.frps.previous", problem) : problem);
        }
    }

    private string FormatAudit(TunnelAuditEntryDto entry)
    {
        var action = Localize($"tunnels.audit.action.{entry.Action}");
        var result = Localize($"tunnels.audit.result.{entry.Result}");
        var problem = string.IsNullOrEmpty(entry.ProblemCode) ? null : Problem(entry.ProblemCode).Resolve();
        return string.Join(" · ", new[] { entry.Timestamp.ToLocalTime().ToString("g"), action, result, problem }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    private void Invalidate()
    {
        LogsText = "";
        _audit = [];
        OnPropertyChanged(nameof(AuditText));
        LogsStatus = AuditStatus = Message("tunnels.login_required");
        RefreshCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _registration.Dispose();
        _lifetime.Dispose();
    }
}
