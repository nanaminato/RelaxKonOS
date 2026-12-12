using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.Tunnels;
using RelaxKonOS.App.Tunnels.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Tunnels;

internal static class TunnelCapabilityChecks
{
    public static void CheckEditor(ShellSettings settings, ISystemLanguage language)
    {
        var client = DispatchProxy.Create<IServerTunnels, TunnelCapabilityClient>();
        var calls = (TunnelCapabilityClient)(object)client;
        var now = DateTimeOffset.UtcNow;
        var server = new TunnelServerProfileDto(Guid.NewGuid(), "test", "example.test", 7000, default, false, default, default, null, 1, now, now);
        var original = new TunnelDefinitionDto(Guid.NewGuid(), server.Id, "existing", "frp", TunnelProtocol.Tcp,
            "localhost", 8080, 8081, null, true, false, false, 42, now, now);
        string Label(string key) => TunnelsLocalization.Resolve(language, key, key);
        var missing = new TunnelDefinitionEditorViewModel(client, [server with { Id = Guid.NewGuid() }], original, Label);
        Check(missing.MissingProfile && !missing.CanSave, "A missing server was silently reassigned.");
        var savedLanguage = settings.Language;
        try
        {
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                foreach (var key in new[] { "tunnels.login_required", "tunnels.unavailable", "tunnels.read_required" })
                {
                    var notice = new TunnelLoginRequiredView(Label, language, key);
                    notice.Measure(new Avalonia.Size(260, 160));
                    var message = notice.FindControl<TextBlock>("Notice")!;
                    Check(message.Text == Label(key) && message.Text != key && message.DesiredSize.Width <= 220,
                        "Missing or overflowing access notice.");
                }
                var vm = new TunnelDefinitionEditorViewModel(client, [server], original, Label);
                var view = new TunnelDefinitionEditorView { DataContext = vm };
                var window = new Window { Content = view, Width = 320, Height = 380 };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    Check(!vm.CanSave && vm.CanCancel() && view.FindControl<Grid>("Fields")!.ColumnDefinitions.Count == 1,
                        "Unchanged or narrow tunnel form is inconsistent.");
                    var port = view.FindControl<TextBox>("LocalPortBox")!;
                    port.Text = "9x";
                    Check(vm.InvalidLocalPort && !vm.SaveCommand.CanExecute(null), "Invalid port reused the last valid value.");
                    port.Text = "65536";
                    Check(vm.InvalidLocalPort, "Oversize port accepted.");
                    port.Text = "9000";
                    vm.RemotePort = "";
                    Check(!vm.CanSave, "TCP accepted an empty remote port.");
                    vm.Protocol = TunnelProtocol.Https;
                    Check(!vm.CanSave, "HTTPS accepted an empty domain.");
                    vm.Domain = "host.example.test";
                    Check(vm.CanSave && !vm.CanCancel() && vm.ConfirmDiscard && !vm.CanEdit, "Dirty close skipped confirmation.");
                    Check(!vm.CanCancel() && vm.CanSave, "Esc did not return to the draft.");
                    vm.DeleteCommand.Execute(null);
                    Check(vm.ConfirmDelete && vm.ConfirmationText.Contains(original.Name) && !vm.CanSave, "Delete lost the original target.");
                    vm.KeepEditingCommand.Execute(null);
                    calls.PendingUpdate = new();
                    var save = vm.SaveCommand.ExecuteAsync(null);
                    Dispatcher.UIThread.RunJobs();
                    Check(!port.IsEffectivelyEnabled && !vm.CanCancel() && !vm.CanDelete && calls.Update is
                        { LocalPort: 9000, RemotePort: null, Domain: "host.example.test", ExpectedRevision: 42 },
                        "Pending save did not freeze the form or sent hidden fields.");
                    calls.PendingUpdate.SetException(new IOException("offline"));
                    Dispatcher.UIThread.RunJobs();
                    save.GetAwaiter().GetResult();
                    Check(vm.CanSave && vm.StatusText.Resolve().Length > 0 && vm.LocalPort == "9000" && vm.Domain == "host.example.test",
                        "Failed save lost the draft.");
                    window.Width = 650;
                    Dispatcher.UIThread.RunJobs();
                    Check(view.FindControl<Grid>("Fields")!.ColumnDefinitions.Count == 2, "Wide editor did not restore columns.");
                }
                finally { window.Close(); }
            }
        }
        finally { settings.Language = savedLanguage; }
        var closed = 0;
        var refreshed = 0;
        var editing = new TunnelDefinitionEditorViewModel(client, [server], original, Label)
        {
            RequestClose = () => closed++,
            SavedAsync = () => { refreshed++; return Task.CompletedTask; },
            Name = "renamed"
        };
        editing.DeleteCommand.Execute(null);
        Check(editing.ConfirmationText.Contains(original.Name) && !editing.ConfirmationText.Contains(editing.Name),
            "Delete should identify the saved tunnel, not its edited name.");
        editing.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(calls.Deleted == original.Id && closed == 1 && refreshed == 1, "Confirmed delete targeted the wrong tunnel.");
        var created = new TunnelDefinitionEditorViewModel(client, [server], null, Label)
        {
            RequestClose = () => closed++,
            SavedAsync = () => { refreshed++; return Task.CompletedTask; },
            Name = "new"
        };
        calls.PendingUpdate = new();
        calls.PendingUpdate.SetResult(original);
        created.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(closed == 2 && refreshed == 2 && calls.Update is { ExpectedRevision: null, Name: "new", RemotePort: 8080 },
            "New tunnel did not close and refresh after successful creation.");
        using var logs = new TunnelLogViewModel(client, server with { Name = new string('A', 180) }, Label);
        var logView = new TunnelLogWindowView { DataContext = logs };
        var logHost = new Window { Content = logView, Width = 320, Height = 280 };
        logHost.Show();
        try
        {
            var output = logView.FindControl<TextBox>("LogOutput")!;
            Dispatcher.UIThread.RunJobs();
            Check(logView.KeyBindings.Single().Command == logs.RefreshCommand && Label("common.refresh") != "common.refresh",
                "Log keyboard shortcut or refresh label missing.");
            logs.AutoRefresh = false;
            logs.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(logs.StatusText.Resolve() == Label("tunnels.logs_empty"), "Missing empty log status.");
            string line = new string('X', 1200);
            calls.Logs = Task.FromResult<IReadOnlyList<TunnelLogEntryDto>>([new(now, "info", line)]);
            logs.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Check(output.IsReadOnly && output.Text!.Contains(line) && output.Bounds.Width is > 0 and <= 320,
                "Paused log view cannot display manual refresh.");
            calls.Logs = Task.FromException<IReadOnlyList<TunnelLogEntryDto>>(new IOException());
            logs.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(logs.LogsText.Contains(line) && logs.StatusText.Resolve().Contains(Label("tunnels.status.failed")),
                "Failed log refresh lost data or feedback.");
            var late = new TaskCompletionSource<IReadOnlyList<TunnelLogEntryDto>>();
            calls.Logs = late.Task;
            var request = logs.RefreshCommand.ExecuteAsync(null);
            Check(!logs.RefreshCommand.CanExecute(null), "Overlapping log requests allowed.");
            logs.Dispose();
            late.SetResult([new(now, "info", "obsolete")]);
            Dispatcher.UIThread.RunJobs();
            Check(request.IsCompletedSuccessfully && string.IsNullOrEmpty(output.Text) && !logs.RefreshCommand.CanExecute(null)
                && logs.StatusText.Resolve() == Label("tunnels.logs_disconnected"), "Expired logs returned after disconnect.");
        }
        finally { logHost.Close(); }
        Console.WriteLine("PASS: Tunnel logs handle narrow layouts, manual refresh, failure and late completion.");
        calls.UseOverview = true;
        using var list = new TunnelManagerViewModel(client, true, Label);
        var definitions = new TunnelDefinitionsView { DataContext = list };
        var host = new Window { Width = 480, Height = 400, Content = definitions };
        host.Show();
        try
        {
            void Refresh()
            {
                list.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
            }
            Refresh();
            Check(list.ShowEmptyDefinitions && list.NeedsServer && !list.NewTunnelCommand.CanExecute(null), "Missing server action.");
            calls.Profiles = [server];
            calls.Items = [original];
            Refresh();
            var grid = definitions.FindControl<DataGrid>("DefinitionsGrid")!;
            grid.SelectedItem = original;
            var updated = original with { Revision = 43, Name = "updated" };
            calls.Items = [updated];
            Refresh();
            Check(ReferenceEquals(grid.SelectedItem, updated) && list.EditTunnelCommand.CanExecute(null), "Lost current tunnel on refresh.");
            calls.FailList = true;
            Refresh();
            Check(list.DefinitionsStale && !list.EditTunnelCommand.CanExecute(null) && ReferenceEquals(grid.SelectedItem, updated), "Unsafe stale list.");
            calls.FailList = false;
            Refresh();
            TunnelDefinitionDto? opened = null;
            list.OpenTunnelEditorAsync = item => { opened = item; return Task.CompletedTask; };
            grid.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Check(opened == updated, "Enter did not open the latest tunnel.");
            calls.Items = [];
            Refresh();
            Check(list.SelectedTunnel is null && list.ShowEmptyDefinitions && !list.NeedsServer, "Deleted selection survived.");
        }
        finally { host.Close(); }
        Console.WriteLine("PASS: Tunnel list handles selection, stale rows, recovery and Enter.");
        Console.WriteLine("PASS: Tunnel editor validates current fields, preserves the server and retains failed edits in three languages.");

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }

    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.tunnels");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var auth = (EventAlertsAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "tunnel-sdk-memory.json"));
        var client = DispatchProxy.Create<IServerTunnels, TunnelCapabilityClient>();
        var calls = (TunnelCapabilityClient)(object)client;
        using var lifetime = new CancellationTokenSource();
        IServerTunnels tunnels = new ServerTunnelsCapability(id, permissions, new ExternalServerConnection(memory.Capture(session)),
            client, lifetime.Token);
        var profile = Guid.NewGuid();

        await RejectAsync<UnauthorizedAccessException>(() => tunnels.ListProfilesAsync());
        permissions.Granted.Add(AppPermissions.ServerTunnelsRead);
        await tunnels.ListProfilesAsync();
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.GetProfileAsync(profile));
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.GetManagedFrpsForEditingAsync());
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.DeleteProfileAsync(profile));
        if (calls.EditorReads != 0) throw new InvalidOperationException("Tunnel edit data reached a read-only application.");

        permissions.Granted.Add(AppPermissions.ServerTunnelsManage);
        await tunnels.GetProfileAsync(profile);
        if (calls.EditorReads != 1) throw new InvalidOperationException("Tunnel edit data was not delegated.");

        var pending = tunnels.GetRuntimeAsync();
        auth.ServiceId = "http://replacement.invalid";
        auth.NotifyStateChanged();
        await RejectAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        await RejectAsync<InvalidOperationException>(() => tunnels.ListProfilesAsync());
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => tunnels.ListProfilesAsync());
        Console.WriteLine("Tunnel SDK read, edit and lifecycle checks passed.");

        static async Task RejectAsync<T>(Func<Task> action) where T : Exception
        {
            try { await action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }
    }
}

public class TunnelCapabilityClient : DispatchProxy
{
    public TaskCompletionSource<TunnelDefinitionDto>? PendingUpdate;
    public UpsertTunnelDefinitionRequest? Update;
    public IReadOnlyList<TunnelServerProfileDto> Profiles = [];
    public IReadOnlyList<TunnelDefinitionDto> Items = [];
    public Task<IReadOnlyList<TunnelLogEntryDto>> Logs = Task.FromResult<IReadOnlyList<TunnelLogEntryDto>>([]);
    public bool FailList;
    public bool UseOverview;
    public Guid? Deleted;
    public int EditorReads { get; private set; }

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IServerTunnels.DeleteTunnelAsync):
                Deleted = (Guid)args![0]!;
                return Task.CompletedTask;
            case nameof(IServerTunnels.CreateTunnelAsync):
                Update = (UpsertTunnelDefinitionRequest)args![0]!;
                return PendingUpdate!.Task;
            case nameof(IServerTunnels.UpdateTunnelAsync):
                Update = (UpsertTunnelDefinitionRequest)args![1]!;
                return PendingUpdate!.Task;
            case nameof(IServerTunnels.ListProfilesAsync):
                return Task.FromResult(Profiles);
            case nameof(IServerTunnels.GetLogsAsync):
                return Logs;
            case nameof(IServerTunnels.ListAsync):
                return FailList ? Task.FromException<IReadOnlyList<TunnelDefinitionDto>>(new IOException()) : Task.FromResult(Items);
            case nameof(IServerTunnels.GetManagedFrpsAsync):
                return Task.FromResult(new ManagedFrpsConfigurationDto("127.0.0.1", 7000, [], null, null, false, false, false, "localhost", null, null, false, default, 1, null));
            case nameof(IServerTunnels.GetProfileAsync):
                EditorReads++;
                return Task.FromResult<TunnelServerProfileDto?>(null);
            case nameof(IServerTunnels.GetRuntimeAsync):
                if (UseOverview) return Task.FromResult(new TunnelRuntimeDto("frpc", default, default, null, null));
                return WaitAsync((CancellationToken)args![0]!);
            default:
                throw new InvalidOperationException($"Unexpected tunnel call: {method?.Name}.");
        }
    }

    private static async Task<TunnelRuntimeDto> WaitAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        throw new InvalidOperationException("The tunnel request must be cancelled.");
    }
}
