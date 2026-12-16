using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Workspace;

/// <summary>
/// The shared dependency area is the only component surface an application keeps. These checks pin
/// that it observes through the same state route as the launch gate, reports absence honestly, and
/// offers navigation without ever carrying an installation command.
/// </summary>
internal static class ComponentDependencySettingsChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: Dependency settings: " + message);
    }

    public static async Task RunAsync(bool checkView = false)
    {
        var navigations = new List<string>();
        var repository = new DependencyRepository();
        EventHandler<AuthSessionStateChangedEventArgs>? changed = null;
        object? Subscribe(EventHandler<AuthSessionStateChangedEventArgs> callback) { changed += callback; return null; }
        object? Unsubscribe(EventHandler<AuthSessionStateChangedEventArgs> callback) { changed -= callback; return null; }
        var workspace = new WorkspaceDto(Guid.NewGuid(), repository.User.Id, "one", default, DateTimeOffset.UtcNow, null);
        var device = new DeviceDto(Guid.NewGuid(), "test", "Windows", "test", null);
        var session = Probe<IAuthSession>((method, args) => method.Name switch
        {
            "get_State" => AuthSessionState.Authenticated,
            "get_ServiceId" => repository.Server,
            "get_CurrentSession" => repository.Session,
            "get_CurrentUser" => repository.User,
            "get_CurrentWorkspace" => workspace,
            "get_CurrentDevice" => device,
            "add_StateChanged" => Subscribe((EventHandler<AuthSessionStateChangedEventArgs>)args![0]!),
            "remove_StateChanged" => Unsubscribe((EventHandler<AuthSessionStateChangedEventArgs>)args![0]!),
            _ => throw new NotSupportedException(method.Name)
        });
        var permission = AppPermissionStatus.Granted;
        var permissionPrompts = 0;
        long revision = 0;
        var permissionUnavailable = false;
        TaskCompletionSource<AppPermissionStatus>? prompt = null;
        var scope = Probe<IAppPermissionScope>((method, _) => method.Name switch
        {
            "GetStatus" => permissionUnavailable ? throw new IOException("store unavailable") : permission,
            "IsGranted" => permission == AppPermissionStatus.Granted,
            "RequestAsync" => AskPermission(),
            _ => throw new NotSupportedException(method.Name)
        });
        Task<AppPermissionStatus> AskPermission() { permissionPrompts++; return prompt?.Task ?? Task.FromResult(permission); }
        var lifecycle = Probe<IComponentLifecycleClient>((method, args) => method.Name switch
        {
            "StateAsync" => repository.Read((string)args![0]!, (CancellationToken)args[1]!),
            _ => throw new InvalidOperationException("The dependency area never freezes or executes a change: " + method.Name)
        });

        using (var settings = new ComponentDependencySettingsViewModel("relaxkonos.tunnels", session, lifecycle, scope, () => revision,
            navigations.Add))
        {
            Check(settings.HasComponents && settings.Components.Select(item => item.ComponentId).Order()
                    .SequenceEqual(new[] { "frpc", "frps" }),
                "The dependency area lists exactly the catalog's alternatives for the application");
            Check(settings.Components.All(item => !item.Name.Resolve().StartsWith("component_center")),
                "A dependency row names the catalog product instead of a raw resource key");
            Check(typeof(ComponentDependencySettingsViewModel).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .All(method => !method.Name.Contains("Install", StringComparison.OrdinalIgnoreCase)
                        && !method.Name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)
                        && !method.Name.Contains("Repair", StringComparison.OrdinalIgnoreCase)
                        && !method.Name.Contains("Rollback", StringComparison.OrdinalIgnoreCase)),
                "The dependency area exposes no installation, repair, rollback or removal command");

            repository.States["frpc"] = ComponentAvailabilityKind.Installed;
            repository.States["frps"] = ComponentAvailabilityKind.Missing;
            await settings.RefreshAsync();
            Check(settings.Components.Single(item => item.ComponentId == "frpc").State == ComponentAvailabilityKind.Installed
                && settings.Components.Single(item => item.ComponentId == "frps").State == ComponentAvailabilityKind.Missing
                && !settings.IsRefreshing && settings.Notice.IsEmpty,
                "Each alternative reports its own measured state without a shared conclusion");
            Check(settings.Components.Single(item => item.ComponentId == "frps").Status.Resolve()
                    == LocalizedText.Get("component_center.dependency.Missing"),
                "A missing component says it is not installed rather than borrowing the installed alternative's label");

            if (checkView)
            {
                var view = new ComponentDependencySettingsView { DataContext = settings };
                var window = new Avalonia.Controls.Window { Content = view };
                try
                {
                    window.Show();
                    var beforeTick = repository.Reads;
                    permission = AppPermissionStatus.Denied;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    void Stop(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (settings.Components.All(row => row.State == ComponentAvailabilityKind.NoPermission))
                            timeout.Cancel();
                    }
                    var lastRow = settings.Components.Last();
                    lastRow.PropertyChanged += Stop;
                    try { Avalonia.Threading.Dispatcher.UIThread.MainLoop(timeout.Token); }
                    finally { lastRow.PropertyChanged -= Stop; }
                    Check(repository.Reads == beforeTick && permissionPrompts == 0
                        && settings.Components.All(row => row.State == ComponentAvailabilityKind.NoPermission),
                        "The attached dependency view detects revocation without a server read or dialog.");
                    window.Content = null;
                    permission = AppPermissionStatus.Granted;
                    await settings.RefreshAsync();
                    permission = AppPermissionStatus.Denied;
                    using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                    Avalonia.Threading.Dispatcher.UIThread.MainLoop(wait.Token);
                    Check(settings.Components[0].State == ComponentAvailabilityKind.Installed,
                        "Detaching the dependency view stops its periodic checks.");
                    window.Content = view;
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Check(settings.Components.All(row => row.State == ComponentAvailabilityKind.NoPermission),
                        "Reattaching the dependency view rechecks access before the next timer tick.");
                    permission = AppPermissionStatus.Granted;
                }
                finally { window.Close(); }
            }

            settings.Components[0].ManageCommand.Execute(null);
            settings.Components[1].ManageCommand.Execute(null);
            Check(navigations.SequenceEqual(new[] { "frpc", "frps" }),
                "Each row navigates to its own component, never to a generic installation page");
            Check(repository.Plans == 0, "Reading dependencies never freezes a plan");

            permission = AppPermissionStatus.Denied;
            await settings.RefreshAsync();
            Check(settings.Components.All(item => item.State == ComponentAvailabilityKind.NoPermission)
                && !settings.Notice.IsEmpty,
                "A denied read permission is reported on every row instead of showing a stale state");
            permission = AppPermissionStatus.Denied;
            var promptsBefore = permissionPrompts;
            await settings.RefreshAsync();
            Check(permissionPrompts == promptsBefore,
                "A decided permission is not re-prompted by a settings refresh");
            permission = AppPermissionStatus.Granted;

            repository.Fail = true;
            await settings.RefreshAsync();
            Check(settings.Components.All(item => item.State == ComponentAvailabilityKind.Unknown),
                "An unreadable component stays unknown instead of looking missing");
            repository.Fail = false;

            repository.PlatformUnsupported = true;
            await settings.RefreshAsync();
            Check(settings.Components.All(item => item.State == ComponentAvailabilityKind.NotRequired),
                "A component the host cannot provide is reported as not required");
            repository.PlatformUnsupported = false;
            var passiveReads = repository.Reads;
            revision += 2;
            settings.CheckVisibleAccess();
            Check(repository.Reads == passiveReads && settings.Components.All(item => item.State == ComponentAvailabilityKind.Unknown),
                "A revoke and regrant between timer ticks invalidates visible evidence.");
            await settings.RefreshAsync();
            passiveReads = repository.Reads;
            permission = AppPermissionStatus.Undecided;
            settings.CheckVisibleAccess();
            permission = AppPermissionStatus.Granted;
            settings.CheckVisibleAccess();
            Check(repository.Reads == passiveReads && permissionPrompts == promptsBefore
                && settings.Components.All(item => item.State == ComponentAvailabilityKind.NoPermission),
                "Expired grants clear visible facts without prompting or restoring them on regrant.");
            await settings.RefreshAsync();
            permissionUnavailable = true;
            settings.CheckVisibleAccess();
            permissionUnavailable = false;
            Check(settings.Components.All(item => item.State == ComponentAvailabilityKind.Unknown),
                "An unreadable permission store hides the previous component observations.");
            repository.Pending = new();
            var delayed = settings.RefreshAsync();
            passiveReads = repository.Reads;
            permission = AppPermissionStatus.Denied;
            settings.CheckVisibleAccess();
            Check(repository.ReadToken.IsCancellationRequested, "Revocation cancels the outstanding component read.");
            permission = AppPermissionStatus.Granted;
            repository.Pending.SetResult(ComponentViewFixture.Create("frpc", null, [], []));
            await delayed;
            Check(repository.Reads == passiveReads && settings.Components.All(item => item.State == ComponentAvailabilityKind.NoPermission),
                "A provider ignoring cancellation cannot publish after a revoke and regrant.");
            repository.Pending = null;
            repository.Pending = new();
            var before = repository.Reads;
            var revoked = settings.RefreshAsync();
            permission = AppPermissionStatus.Denied;
            repository.Pending.SetResult(ComponentViewFixture.Create("frpc", null, [], []));
            await revoked;
            Check(repository.Reads == before + 1 && settings.Components.All(item => item.State == ComponentAvailabilityKind.NoPermission),
                "Revocation drops the first reply, clears old evidence and stops the second read.");
            repository.Pending = null;
            permission = AppPermissionStatus.Granted;
            await settings.RefreshAsync();
            repository.Server = "service-b";
            changed?.Invoke(session, new(AuthSessionState.Authenticated));
            Check(settings.Components.All(item => item.State == ComponentAvailabilityKind.Unknown),
                "A host switch clears already displayed dependency states.");
            before = repository.Reads;
            await settings.RefreshAsync();
            Check(repository.Reads == before, "A stale settings window cannot retarget its reads.");
        }
        Check(changed is null, "Disposal releases the settings login subscription.");
        using (var settings = new ComponentDependencySettingsViewModel("relaxkonos.tunnels", session, lifecycle, scope, () => revision, navigations.Add))
        {
            permission = AppPermissionStatus.Undecided;
            prompt = new();
            var before = repository.Reads;
            var pending = settings.RefreshAsync();
            repository.Server = "service-c";
            permission = AppPermissionStatus.Granted;
            prompt.SetResult(permission);
            await pending;
            Check(repository.Reads == before && settings.Components.All(item => item.State == ComponentAvailabilityKind.Unknown),
                "Permission approval after host replacement cannot authorize reads against the new host.");
        }

        foreach (var switchDevice in new[] { false, true })
        {
            using var settings = new ComponentDependencySettingsViewModel("relaxkonos.tunnels", session, lifecycle, scope, () => revision, navigations.Add);
            var before = repository.Reads;
            repository.Pending = new();
            var pending = settings.RefreshAsync();
            if (switchDevice) device = device with { Id = Guid.NewGuid() };
            else workspace = workspace with { Id = Guid.NewGuid() };
            repository.Pending.SetResult(ComponentViewFixture.Create("frpc", null, [], []));
            await pending;
            Check(repository.Reads == before + 1 && settings.Components.All(item => item.State == ComponentAvailabilityKind.Unknown),
                $"Late dependency reads cannot follow a changed {(switchDevice ? "device" : "workspace")}.");
            repository.Pending = null;
        }

        using (var signedOut = new ComponentDependencySettingsViewModel("relaxkonos.tunnels",
            Probe<IAuthSession>((method, _) => method.Name == "get_State" ? AuthSessionState.Unauthenticated : null),
            null, Probe<IAppPermissionScope>((method, _) => throw new NotSupportedException(method.Name)), () => 0, _ => { }))
        {
            await signedOut.RefreshAsync();
            Check(!signedOut.Notice.IsEmpty && signedOut.Components.All(item => item.State == ComponentAvailabilityKind.Unknown),
                "Without a signed-in host the area explains itself and claims no state");
        }
    }

    private static T Probe<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var value = DispatchProxy.Create<T, AvailabilityApiProbe>();
        ((AvailabilityApiProbe)(object)value).Handler = handler;
        return value;
    }

    private sealed class DependencyRepository
    {
        public string Server { get; set; } = "service-a";
        public SessionDto Session { get; } = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, SessionStatus.Active, Guid.NewGuid(), "password", DateTimeOffset.UtcNow);
        public UserDto User { get; } = new(Guid.NewGuid(), "operator", HostPlatformKind.Linux, "operator", DateTimeOffset.UtcNow, null);
        public Dictionary<string, ComponentAvailabilityKind> States { get; } = new(StringComparer.Ordinal)
        {
            ["frpc"] = ComponentAvailabilityKind.Installed, ["frps"] = ComponentAvailabilityKind.Installed
        };
        public bool Fail { get; set; }
        public bool PlatformUnsupported { get; set; }
        public int Plans { get; private set; }

        public TaskCompletionSource<ComponentStateView>? Pending { get; set; }
        public int Reads { get; private set; }
        public CancellationToken ReadToken { get; private set; }
        public Task<ComponentStateView> Read(string componentId, CancellationToken token)
        {
            ReadToken = token;
            Reads++;
            if (Pending is not null) return Pending.Task;
            if (Fail) return Task.FromException<ComponentStateView>(new HttpRequestException("offline"));
            var kind = States.GetValueOrDefault(componentId, ComponentAvailabilityKind.Unknown);
            if (PlatformUnsupported)
                return Task.FromResult(ComponentViewFixture.Create(componentId, null,
                    [new(ComponentSourceMode.SystemPackage, "linux", false, ComponentProblemCodes.PlatformUnsupported, "apt")],
                    [ComponentProblemCodes.PlatformUnsupported]));
            var ownership = kind switch
            {
                ComponentAvailabilityKind.Installed => RuntimeOwnership.Managed,
                ComponentAvailabilityKind.Missing => RuntimeOwnership.Absent,
                ComponentAvailabilityKind.External => RuntimeOwnership.External,
                _ => RuntimeOwnership.Unknown
            };
            return Task.FromResult(ComponentViewFixture.Create(componentId, new(componentId, "host-a", 3, ownership,
                ComponentSourceMode.SystemPackage, new RuntimeTarget("linux", "x64", null, null, RuntimeInstallMode.SystemPackage, "systemd"),
                kind == ComponentAvailabilityKind.Installed ? "1.2.3" : null, false),
                [new(ComponentSourceMode.SystemPackage, "linux", true, null, "apt")], []));
        }
    }
}
