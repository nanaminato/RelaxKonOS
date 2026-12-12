using System.ComponentModel;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Apps.AppInstaller;
using RelaxKonOS.Client.Apps.WebServers;
using Size = RelaxKonOS.Core.Primitives.Size;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.FileServices.Views;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Common;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Deployment;
using RelaxKonOS.WindowManager;
using AppContext = RelaxKonOS.AppSDK.AppContext;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

using RelaxKonOS.Client.Apps.ProxyServer;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Apps.Explorer.Views;

/// <summary>Supplies desktop services to the Component Center workspace.</summary>
public sealed class ComponentCenterHostWorkspace(IServiceProvider services) : IComponentCenterWorkspace
{
    internal static ExplorerPickerOptions ServerPackageOptions { get; } =
        new ExplorerPickerOptions(ExplorerPickerMode.OpenFile, AllowMultiple: false,
            Filters: [new ExplorerFileFilter(LocalizedText.Ref("component_center.download.archive"), ["*.zip", "*.tar.gz", "*.gz"])]);

    private ComponentCenterViewModel? _model;
    public bool CanNavigate(Uri uri) => ComponentCenterNavigation.TryParse(uri, out _);
    public void Navigate(Uri uri)
    {
        if (_model is null || !ComponentCenterNavigation.TryParse(uri, out var target)) return;
        if (target!.HostId != _model.HostIdentity || (target.Page == ComponentCenterPage.ServerModules
                ? _model.ServerModules?.IsCurrent != true : _model.Runtime.IsInvalidated))
        {
            _model.Notice = LocalizedStatus.Key("component_center.host_mismatch");
            return;
        }
        var taskTarget = target.Page is ComponentCenterPage.Tasks or ComponentCenterPage.Workloads;
        _model.Locate(taskTarget ? target with { Page = ComponentCenterPage.All, WorkloadId = null } : target);
        if (target.Page == ComponentCenterPage.ServerModules) _model.ServerModules?.LocateModule(target.ModuleId);
        if (target.WorkloadId is { } workload)
            _model.TaskWorkload = _model.TaskWorkloads.FirstOrDefault(item => item.WorkloadId == workload);
        if (taskTarget) _ = _model.OpenTasksCommand.ExecuteAsync(null);
        // Navigation only changes context, never a draft or approval.
        _model.Notice = LocalizedStatus.Key("component_center.located");
    }
    private static Control BindModuleReview(Control view, ServerModulesViewModel model)
    {
        view.DataContext = model;
        return view;
    }

    public void Open(ComponentCenterViewFactories views, Func<string, Control, ManagedWindow> showWorkspace)
    {
        var context = new AppContext(new AppId("relaxkonos.component-center"), services.GetRequiredService<IWindowManager>(), services);
        var session = (IAuthSession?)context.Services.GetService(typeof(IAuthSession));
        if (session?.State != AuthSessionState.Authenticated) return;
        if (context.Services.GetService(typeof(IRuntimeCatalogClient)) is not IRuntimeCatalogClient catalog) return;
        var runtime = new ProxyServerRuntimeViewModel(catalog);
        // The Proxy Manager runtime is already fully implemented on Server and Helper; the center
        // observes it instead of asking users to keep using the application's own runtime page.
        var mihomo = context.Services.GetService(typeof(IMihomoRuntimeCatalogClient)) is IMihomoRuntimeCatalogClient mihomoCatalog
            ? new ProxyServerRuntimeViewModel(mihomoCatalog) : null;
        var additionalRuntimes = mihomo is null
            ? new Dictionary<string, ProxyServerRuntimeViewModel>()
            : new Dictionary<string, ProxyServerRuntimeViewModel> { ["mihomo"] = mihomo };
        var drafts = (ComponentDraftStore?)context.Services.GetService(typeof(ComponentDraftStore))
            ?? throw new InvalidOperationException("Component draft store is not registered.");
        var model = new ComponentCenterViewModel(views.CreateSearchState(), runtime, drafts, session.ServiceId!, session.CurrentUser!.Id,
            (ITaskPlanPreviewClient?)context.Services.GetService(typeof(ITaskPlanPreviewClient)),
            (ITaskExecutionClient?)context.Services.GetService(typeof(ITaskExecutionClient)),
            (ComponentTaskReferenceStore?)context.Services.GetService(typeof(ComponentTaskReferenceStore)),
            additionalRuntimes,
            (context.Services.GetService(typeof(IEnumerable<IComponentHostObserver>)) as IEnumerable<IComponentHostObserver>)?.ToArray(),
            context.Services.GetService(typeof(IComponentLifecycleClient)) as IComponentLifecycleClient,
            hostPlatform: session.CurrentServer?.Platform switch { HostPlatformKind.Windows => "windows", HostPlatformKind.Linux => "linux", _ => null });
        if (context.Services.GetService(typeof(RelaxKonOS.AppSDK.IServerGit)) is RelaxKonOS.AppSDK.IServerGit git)
        {
            model.GitEngine = new ComponentGitEngineStatus(git);
            model.GitEngine.PropertyChanged += (_, _) => model.RefreshGitState();
        }
        model.ConnectionAvailable = true;
        var desktopPackages = context.Services.GetService(typeof(RelaxKonOS.Client.Services.Developer.DeveloperPackageManager))
            as RelaxKonOS.Client.Services.Developer.DeveloperPackageManager;
        if (context.Services.GetService(typeof(IHttpClientFactory)) is IHttpClientFactory moduleHttp)
            model.ServerModules = new ServerModulesViewModel(new RelaxKonOS.Client.Services.Modules.ServerModuleManagementClient(
                moduleHttp.CreateClient(RelaxKonOS.Client.Services.Modules.ServerModuleCatalog.HttpClientName), session),
                views.CreateModuleBrowseState(LocalizedText.Get),
                context.Services.GetService(typeof(RelaxKonOS.Client.Services.Modules.ServerModuleReferenceStore)) as RelaxKonOS.Client.Services.Modules.ServerModuleReferenceStore,
                session.ServiceId, session.CurrentUser!.Id)
            {
                InstalledApplicationDependents = moduleId => desktopPackages?.RequiredBy(
                    new DeploymentPackageKey(RelaxKonOS.Deployment.DeploymentPackageKind.ServerModule, moduleId)) ?? [],
            };
        if (context.Services.GetService(typeof(RelaxKonOS.AppSDK.IServerWebServers)) is RelaxKonOS.AppSDK.IServerWebServers web
            && context.Services.GetService(typeof(RelaxKonOS.Client.Services.Privileged.IHostElevationBroker)) is RelaxKonOS.Client.Services.Privileged.IHostElevationBroker elevations)
        {
            model.NginxSelection = new ComponentNginxSelection(web, new WebServerWindowConnection(session), session.CurrentServer?.Platform,
                context.Permissions, new WebServerAuthorization(elevations));
        }
        if (context.Services.GetService(typeof(RelaxKonOS.ManagedRuntimes.Catalog.ComponentCatalogSourceStore))
            is RelaxKonOS.ManagedRuntimes.Catalog.ComponentCatalogSourceStore componentSources)
        {
            ComponentCatalog.UseSources(componentSources);
            model.CatalogSources = new CatalogSourcesViewModel(componentSources, views.CreateCatalogSourceDraft());
        }
        var login = session.CurrentSession;
        var view = new ComponentCenterWorkspace(model, views.CreateMain, views.CreateModules);
        var availability = context.Services.GetService(typeof(ApplicationAvailabilityService)) as ApplicationAvailabilityService;
        RelaxKonOS.Protocol.ManagedRuntimes.RuntimeInstallationSnapshot? lastObservation = null;
        System.ComponentModel.PropertyChangedEventHandler observed = (sender, args) =>
        {
            if (args.PropertyName != nameof(runtime.Installation) || sender is not ProxyServerRuntimeViewModel changed
                || ReferenceEquals(lastObservation, changed.Installation)) return;
            lastObservation = changed.Installation;
            availability?.Clear(); // A lifecycle refresh invalidates launch badges; the next open checks the host again.
        };
        runtime.PropertyChanged += observed;
        if (mihomo is not null) mihomo.PropertyChanged += observed;
        var applications = context.Services.GetService(typeof(RelaxKonOS.Runtime.ApplicationManager)) as RelaxKonOS.Runtime.ApplicationManager;
        view.OpenApplication = applicationId => applications?.Launch(new AppId(applicationId));
        RelaxKonOS.WindowManager.ModalDialog<bool>? taskDialog = null;
        var taskDialogOpen = false;
        ManagedWindow window;
        try
        {
            window = showWorkspace(LocalizedText.Get("application.relaxkonos.component-center.display_name"), view);
        }
        catch
        {
            model.Dispose();
            mihomo?.Dispose();
            runtime.Dispose();
            throw;
        }
        _model = model;
        if (context.Services.GetService<AppPackageInstallerService>() is { } desktopInstaller
            && desktopPackages is not null)
        {
            model.DesktopInstalledVersion = id => desktopPackages.FindInstalled(id)?.Version;
            model.ReviewDesktopPackageAsync = async id =>
            {
                var plan = await new RoappComponentInstallerProvider(desktopInstaller).PlanAsync(
                    ComponentCatalog.SourceFor(id), id);
                using var review = new RelaxKonOS.Client.Apps.AppInstaller.ViewModels.AppInstallerViewModel(desktopInstaller)
                {
                    AllowPackageSelection = false,
                    JointDeployment = context.Services.GetService<JointAppDeploymentService>(),
                };
                await review.QueueCatalogPlanAsync(plan);
                await context.ShowDialogAsync<bool>(window, LocalizedText.Get("app_installer.title"),
                    dialog => AppInstallerApp.CreateCatalogReview(dialog, review), new Size(720, 650));
                model.RefreshDesktopPackages();
            };
            model.RefreshDesktopPackages();
        }
        model.SelectLocalComponentPackageAsync = async task =>
        {
            var top = TopLevel.GetTopLevel(view);
            if (top is null) return null;
            var files = await UsageFilePicker.OpenFilePickerAsync(top.StorageProvider, new FilePickerOpenOptions
            {
                Title = LocalizedText.Get("component_center.download.local_picker"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(LocalizedText.Get("component_center.download.archive")) { Patterns = ["*.zip", "*.tar.gz", "*.gz"] }]
            }, UsageMemoryStore.Capture(context), "ComponentCenter.package");
            if (files.FirstOrDefault() is not { } file) return null;
            await using var stream = await file.OpenReadAsync();
            return await task.UploadPackageAsync(file.Name, stream) is { } reference ? new ComponentPackageSelection(reference, file.Name) : null;
        };
        model.SelectServerComponentPackageAsync = async task =>
        {
            if (context.Services.GetService(typeof(IExplorerClient)) is not IExplorerClient files) return null;
            var selected = await context.ShowDialogAsync<IReadOnlyList<string>>(window,
                LocalizedText.Get("component_center.download.server_picker"), dialog =>
                {
                    var picker = new ExplorerViewModel(files, ServerPackageOptions,
                        paths => dialog.Close(paths), usageMemory: UsageMemoryStore.Capture(context), memoryPurpose: "ComponentCenter.package") { CancelAction = dialog.Cancel };
                    _ = picker.LoadRootAsync();
                    return ServerFilePickerView.ForDialog(picker, dialog.Result);
                }, new Size(800, 560));
            if (selected?.FirstOrDefault() is not { } path) return null;
            return await task.CreateFileReferenceAsync(path) is { } reference ? new ComponentPackageSelection(reference, path) : null;
        };
        model.OpenComponentDownloadAsync = url =>
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            return Task.CompletedTask;
        };
        model.ShowTasksDialogAsync = async () =>
        {
            if (taskDialogOpen) return;
            taskDialogOpen = true;
            try
            {
                await context.ShowDialogAsync<bool>(window, LocalizedText.Get("component_center.task_dialog.title"), dialog =>
                {
                    taskDialog = dialog;
                    dialog.CanCancelAsync = () => Task.FromResult(!model.IsTaskBusy && !model.IsInspecting);
                    return views.CreateTaskDialogLayout(new ComponentTaskDialogPresentation(model, dialog.Cancel));
                }, new Size(840, 720));
            }
            finally { taskDialog = null; taskDialogOpen = false; }
        };
        // Every server-module decision is a modal surface owned by this window: the page states
        // facts, the dialog holds the one irreversible step. Closing a review keeps the frozen plan
        // (a validated package upload is expensive to redo) and the page states it as a pending row
        // that reopens this dialog; only the row's explicit discard drops it.
        if (model.ServerModules is { } modules)
        {
            var planSize = new Size(620, 460);
            modules.PlanReviewRequested = async () => await ShowOwnedAsync<bool>(
                LocalizedText.Get("server_modules.plan.title"),
                dialog => BindModuleReview(views.CreateModulePlan(dialog), modules), planSize);
            modules.PackagePlanReviewRequested = async () => await ShowOwnedAsync<bool>(
                LocalizedText.Get("server_modules.package_plan.title"),
                dialog => BindModuleReview(views.CreateModulePlan(dialog), modules), planSize);
            modules.PolicyEditorRequested = async () =>
            {
                var requested = await ShowOwnedAsync<bool>(LocalizedText.Get("server_modules.policy"),
                    dialog => BindModuleReview(views.CreateModulePolicy(dialog), modules), new Size(560, 470));
                if (requested == true) await modules.SetPolicyCommand.ExecuteAsync(null);
            };
            modules.PrivilegeReviewRequested = async () => await ShowOwnedAsync<bool>(
                LocalizedText.Get("server_modules.privilege_title"),
                dialog => BindModuleReview(views.CreateModulePrivilege(dialog), modules), new Size(600, 560));
            modules.ConsentEditorRequested = async () => await ShowOwnedAsync<bool>(
                LocalizedText.Get("server_modules.consent_title"),
                dialog => BindModuleReview(views.CreateModuleConsent(dialog), modules), new Size(700, 660));
        }
        if (model.NginxSelection is { } nginxSelection)
            nginxSelection.RequestIntegrationConfirmationAsync = candidate => ConfirmAsync(
                LocalizedText.Get("webservers.integration.confirmation.title"), ComponentNginxSelection.IntegrationMessage(candidate),
                LocalizedText.Get("webservers.integration.confirmation.confirm"));
        if (model.NginxSelection is { } nginxMaintenance)
            nginxMaintenance.RequestManagedUninstallConfirmationAsync = () => ConfirmAsync(
                LocalizedText.Get("webservers.managed.uninstall.title"), LocalizedText.Get("webservers.managed.uninstall.message"));
        foreach (var host in new ProxyServerRuntimeViewModel?[] { runtime, mihomo })
        {
            if (host is null) continue;
            var target = host;
            target.ConfirmAsync = (title, message) => ConfirmAsync(title.Resolve(), message.Resolve());
            target.PasswordPromptAsync = () => ShowOwnedAsync<string?>(
                LocalizedText.Get("installation.elevation_title"),
                dialog => new RelaxKonOS.WindowManager.FileServicesPasswordDialogView(dialog, LocalizedText.Get,
                    LocalizedText.Get("installation.elevation_title"), LocalizedText.Get("installation.elevation_message")),
                new Size(460, 230));
        }
        if (context.Services.GetService(typeof(RelaxKonOS.Client.Services.Installation.InstallationClient))
                is RelaxKonOS.Client.Services.Installation.InstallationClient installationClient
            && context.Services.GetService(typeof(RelaxKonOS.Client.Services.AppSettings.IAppSettingsClient))
                is RelaxKonOS.Client.Services.AppSettings.IAppSettingsClient settings)
        {
            foreach (var (componentId, serviceId) in new[] {
                ("sing-box", RelaxKonOS.Protocol.Installations.InstallationServiceId.SingBox),
                ("git", RelaxKonOS.Protocol.Installations.InstallationServiceId.Git),
                ("tailscale", RelaxKonOS.Protocol.Installations.InstallationServiceId.Tailscale),
                ("nginx", RelaxKonOS.Protocol.Installations.InstallationServiceId.Nginx),
                ("mihomo", RelaxKonOS.Protocol.Installations.InstallationServiceId.Mihomo),
                ("squid", RelaxKonOS.Protocol.Installations.InstallationServiceId.Squid),
                ("postgresql", RelaxKonOS.Protocol.Installations.InstallationServiceId.PostgreSql),
                ("samba", RelaxKonOS.Protocol.Installations.InstallationServiceId.Smb),
                ("docker", RelaxKonOS.Protocol.Installations.InstallationServiceId.Docker),
                ("frpc", RelaxKonOS.Protocol.Installations.InstallationServiceId.Frp),
                ("frps", RelaxKonOS.Protocol.Installations.InstallationServiceId.Frp) })
            {
                var task = new InstallationTaskViewModel(DesktopInstallationText.Instance, installationClient,
                    new RelaxKonOS.Client.Services.AppSettings.ExternalAppSettings(context.AppId, settings),
                    serviceId, true, () => model.RefreshPackageInstallationAsync(componentId),
                    () => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                        .GetRequiredService<RelaxKonOS.Client.Services.Privileged.IHostElevationBroker>(context.Services)
                        .RequestGrantAsync(RelaxKonOS.Client.Services.Installation.InstallationClient.ElevationCapability(serviceId), serviceId.ToString().ToLowerInvariant()), "installation." + componentId);
                model.AttachPackageInstallation(componentId, task);
                if (componentId == "nginx")
                    model.ReviewServiceStopAsync = current => ReviewServiceStopAsync(installationClient, current);
                if (componentId == "nginx" && model.NginxSelection is { } selectedNginx)
                    selectedNginx.AttachManagedRuntimeActions(task.DismissInactiveFeedback,
                        () => task.SubmitAsync(RelaxKonOS.Protocol.Installations.InstallationOperationKind.Uninstall,
                            new RelaxKonOS.Protocol.Installations.NginxInstallationRequest(true)));
                _ = task.RestoreAsync(); // Observe only, including after a window is reopened.
            }
            model.ConfirmPackageInstallAsync = freeze =>
            {
                var package = freeze.Target!.Package;
                var pin = freeze.Target.Pin;
                var installer = freeze.Target.Installer;
                var installedPackage = freeze.Target.InstalledPackage;
                var dependencies = package is not null ? string.Join("\n", package.AlsoInstalls.Select(item =>
                    $"{item.FileName} · {item.Bytes} B · {ComponentDigestText.Of(item.Sha256, item.Md5)}")) : installer is not null ? "Windows Installer (MSI) · Tailscale Inc."
                        : installedPackage is not null ? installedPackage.PackageName : string.Join(", ", pin?.AffectedComponents ?? new[] { "frpc", "frps" });
                return ConfirmAsync(LocalizedText.Get("component_center.native.action." + freeze.Request!.Change),
                    LocalizedStatus.Format("component_center.native.confirm", LocalizedText.Get("component_center.native.action." + freeze.Request!.Change), freeze.State!.HostId,
                        package?.Version ?? installer?.Version ?? pin?.Version ?? freeze.State!.ActiveVersion ?? "—", package?.RepositoryId ?? installer?.DownloadUrl ?? pin?.SourceUri ?? "—",
                        package is not null ? ComponentDigestText.Of(package.Sha256, package.Md5) : installer?.Sha256 ?? pin?.Sha256 ?? "—",
                        dependencies, freeze.Request!.ComponentId).Resolve());
            };
        }
        model.ConfirmPackageRegistrationAsync = identity => ConfirmAsync(
            LocalizedText.Get(model.HasExternalPackageChange ? "component_center.package.acknowledge" : "component_center.package.register"),
            LocalizedStatus.Format(model.HasExternalPackageChange ? "component_center.package.acknowledge_confirm" : "component_center.package.register_confirm",
                model.HostIdentity, identity.PackageName, identity.Version, identity.Architecture, identity.ExecutableSha256).Resolve());
        model.ConfirmPostgreSqlRecoveryAsync = () => ConfirmAsync(LocalizedText.Get("database.recover"), LocalizedText.Get("database.confirm.Recover"));
        model.ConfirmPackageRecoveryAsync = (component, operation, action) => ConfirmAsync(
            LocalizedText.Get("component_center.package.recovery." + action),
            LocalizedStatus.Format(action == RelaxKonOS.Protocol.ManagedRuntimes.ComponentRecoveryAction.ConfigureOfficialSource
                ? "component_center.package.tailscale_source_confirm" : action == RelaxKonOS.Protocol.ManagedRuntimes.ComponentRecoveryAction.RefreshSources
                ? "component_center.package.refresh_confirm" : "component_center.package.recovery_confirm", component, operation,
                LocalizedText.Get("component_center.package.recovery." + action)).Resolve());
        model.ConfirmTaskAsync = async plan => await ShowOwnedAsync<bool>(LocalizedText.Get("component_center.task_confirm_title"),
            dialog => views.CreateTaskPlanConfirmation(dialog, new TaskPlanConfirmationPresentation(plan, LocalizedText.Get, LocalizedText.Format, step =>
            {
                var row = new ComponentInspectionStep(step);
                return (row.Title.Resolve(), row.Effects.Resolve());
            })), new Size(720, 600)) == true;
        model.TaskCredentialsAsync = () => ShowOwnedAsync<RelaxKonOS.AppSDK.HostAdministratorCredentials?>(
            LocalizedText.Get("installation.elevation_title"), dialog => new HostAdministratorCredentialsDialogView(dialog,
                LocalizedText.Get("component_center.task_credentials"), null, session.CurrentUser?.Username ?? ""), new Size(560, 340));
        model.ConfirmTaskRecoveryAsync = (action, recovery) => ConfirmAsync(LocalizedText.Get("component_center.task_recovery_action." + action),
            LocalizedStatus.Format("component_center.task_recovery_confirm", recovery.Run.HostId, recovery.Recovery.OperationId,
                LocalizedText.Get("component_center.task_recovery_effect." + action)).Resolve());
        window.CanCloseAsync = async () =>
        {
            if (!model.HasDrafts || runtime.IsBusy || mihomo?.IsBusy == true) return true;
            var keep = true; // Dismissing the dialog never discards a draft.
            await context.ShowDialogAsync<bool>(window, LocalizedText.Get("component_center.close_title"), dialog =>
                new ConfirmDialogView { DataContext = new ConfirmDialogViewModel(
                    LocalizedText.Get("component_center.close_message"), value => { keep = value; dialog.Close(value); },
                    LocalizedText.Get("component_center.keep"), LocalizedText.Get("component_center.discard")) }, new Size(560, 280));
            if (!keep) model.DiscardCommand.Execute(null);
            model.Persist();
            return true;
        };
        // Closing the UI must not cancel a host transaction already accepted by the ledger.
        var access = new ComponentCenterAccess(session, context.Permissions, runtime,
            () => session.CurrentServer?.Capabilities.Contains(ServerCapabilities.Components) == true,
            connected => model.ConnectionAvailable = connected,
            mihomo is null ? null : [mihomo]);
        runtime.RefreshAccess = access.Synchronize;
        if (mihomo is not null) mihomo.RefreshAccess = access.Synchronize;
        EventHandler<AuthSessionStateChangedEventArgs> sessionChanged = (_, _) =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(access.Synchronize);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => model.ServerModules?.Invalidate());
        };
        session.StateChanged += sessionChanged;
        var taskRefresh = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        taskRefresh.Tick += async (_, _) =>
        {
            access.Synchronize();
            if (model.ShowServerModules && model.ServerModules is { ShouldObserveOperation: true } modules)
                await modules.ObserveOperationAsync();
            var wasTaskActive = model.CurrentTaskRun?.State is RelaxKonOS.Protocol.TaskOrchestration.TaskRunState.Queued or RelaxKonOS.Protocol.TaskOrchestration.TaskRunState.Running or RelaxKonOS.Protocol.TaskOrchestration.TaskRunState.Cancelling;
            await model.TickTaskAsync();
            if (runtime.CanRead && !runtime.IsBusy && !model.IsTaskBusy && !runtime.IsInvalidated && (runtime.HasActiveOperation || wasTaskActive))
                await runtime.RefreshActiveOperationAsync();
            // The selected component may be the Proxy Manager runtime; refresh only what it owns.
            if (model.DetailRuntime is { } active && !ReferenceEquals(active, runtime) && active.CanRead
                && !active.IsBusy && !active.IsInvalidated && active.HasActiveOperation)
                await active.RefreshActiveOperationAsync();
        };
        taskRefresh.Start();
        System.ComponentModel.PropertyChangedEventHandler? selectedDomainChanged = null;
        EventHandler packagesChanged = (_, _) => model.ServerModules?.Notify();
        EventHandler<RelaxKonOS.WindowManager.ManagedWindow>? closed = null;
        closed = (_, current) =>
        {
            if (!ReferenceEquals(current, window)) return;
            context.WindowManager.WindowClosed -= closed; session.StateChanged -= sessionChanged;
            if (desktopPackages is not null) desktopPackages.PackagesChanged -= packagesChanged;
            taskRefresh.Stop();
            runtime.RefreshAccess = null;
            if (ReferenceEquals(_model, model)) _model = null;
            runtime.PropertyChanged -= observed;
            if (mihomo is not null)
            {
                mihomo.PropertyChanged -= observed;
                mihomo.RefreshAccess = null;
                mihomo.Dispose();
            }
            model.PropertyChanged -= selectedDomainChanged;
            model.ShowTasksDialogAsync = null;
            // Review surfaces belong to this window; a closed window must not keep them reachable.
            if (model.ServerModules is { } closedModules)
            {
                closedModules.PlanReviewRequested = null; closedModules.PackagePlanReviewRequested = null;
                closedModules.PolicyEditorRequested = null; closedModules.PrivilegeReviewRequested = null;
                closedModules.ConsentEditorRequested = null;
            }
            model.Dispose();
            runtime.Dispose();
        };
        var preparingDomain = false;
        var initializing = true;
        string? preparedDomain = null;
        selectedDomainChanged = async (_, args) =>
        {
            if (args.PropertyName != nameof(model.SelectedDefinition) || initializing || model.IsRefreshingComponents || preparingDomain || !runtime.CanRead || runtime.IsInvalidated || preparedDomain == model.SelectedDefinition?.ComponentId) return;
            preparingDomain = true;
            preparedDomain = model.SelectedDefinition?.ComponentId;
            try
            {
                switch (model.SelectedDefinition?.ComponentId)
                {
                    case "nginx" when model.NginxSelection is { } nginx:
                    {
                        if (await PermissionAsync(AppPermissions.ServerWebServersRead))
                        {
                            await PermissionAsync(AppPermissions.ServerWebServersManage);
                            await nginx.RefreshCommand.ExecuteAsync(null);
                        }

                        break;
                    }
                    case "git" when model.GitEngine is { } gitEngine:
                    {
                        if (await PermissionAsync(AppPermissions.ServerGitRead))
                        {
                            model.GitCanManage = await PermissionAsync(AppPermissions.ServerGitManage);
                            await gitEngine.RefreshEngineStatusCommand.ExecuteAsync(null);
                            model.NotifyGit();
                        }

                        break;
                    }
                }

                if (model.CanResolvePackage)
                    await model.ResolvePackageCommand.ExecuteAsync(null);
                if (model.ShowOfficialDownloads)
                {
                    try { await model.RefreshPackageInstallationAsync(model.SelectedDefinition!.ComponentId); }
                    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException or OperationCanceledException)
                    { model.OfficialDownloadNotice = LocalizedStatus.Key("component_center.package.problem.state_unavailable"); }
                    await model.LoadOfficialReleasesAsync(false);
                }
            }
            finally
            {
                preparingDomain = false;
                if (preparedDomain != model.SelectedDefinition?.ComponentId)
                    selectedDomainChanged?.Invoke(model, new PropertyChangedEventArgs(nameof(model.SelectedDefinition)));
            }
        };
        model.PropertyChanged += selectedDomainChanged;
        context.WindowManager.WindowClosed += closed;
        if (desktopPackages is not null) desktopPackages.PackagesChanged += packagesChanged;
        _ = InitializeAsync();
        async Task InitializeAsync()
        {
            if (session.CurrentServer?.Capabilities.Contains(ServerCapabilities.Components) != true)
            {
                runtime.OutcomeText = LocalizedStatus.Key("proxy_server.problem.platform_unsupported");
                if (mihomo is not null) mihomo.OutcomeText = runtime.OutcomeText;
                return;
            }
            if (!await PermissionAsync(AppPermissions.ServerComponentsRead))
            {
                runtime.OutcomeText = LocalizedStatus.Key("proxy_server.permission_denied");
                if (mihomo is not null) mihomo.OutcomeText = runtime.OutcomeText;
                return;
            }
            runtime.CanRead = true;
            runtime.CanManage = session.AssignedRole == RelaxKonOS.Protocol.Workspace.DeviceRole.Controller
                && await PermissionAsync(AppPermissions.ServerComponentsManage);
            access.Synchronize();
            await model.RefreshComponentStatesAsync();
            initializing = false;
            selectedDomainChanged?.Invoke(model, new PropertyChangedEventArgs(nameof(model.SelectedDefinition)));
        }
        async Task<bool> PermissionAsync(string permission)
        {
            var status = context.Permissions.GetStatus(permission);
            if (status == AppPermissionStatus.Undecided) status = await context.Permissions.RequestAsync(permission);
            return status == AppPermissionStatus.Granted && !runtime.IsInvalidated && session.State == AuthSessionState.Authenticated
                && ReferenceEquals(login, session.CurrentSession);
        }
        Task<TResult?> ShowOwnedAsync<TResult>(string title, Func<RelaxKonOS.WindowManager.ModalDialog<TResult>, Avalonia.Controls.Control> factory, RelaxKonOS.Core.Primitives.Size size)
            => taskDialog is { } activeTaskDialog ? activeTaskDialog.ShowDialogAsync(title, factory, size)
                : context.ShowDialogAsync(window, title, factory, size);

        async Task ReviewServiceStopAsync(RelaxKonOS.Client.Services.Installation.InstallationClient client,
            InstallationTaskViewModel task)
        {
            if (context.Services.GetService(typeof(RelaxKonOS.Client.Services.Privileged.IHostElevationBroker))
                is not RelaxKonOS.Client.Services.Privileged.IHostElevationBroker broker) return;

            var original = task.Operation?.OperationId;
            var host = session.EffectiveBaseUrl;
            bool IsCurrent() => model.CanReviewServiceStop && ReferenceEquals(model.PackageInstallation, task)
                && task.Operation?.OperationId == original && ReferenceEquals(login, session.CurrentSession)
                && session.EffectiveBaseUrl == host && session.State == AuthSessionState.Authenticated;
            if (!IsCurrent()) return;

            try
            {
                var services = (await client.ListNativeServicesAsync(default))
                    .Where(service => service.Status is "running" or "active")
                    .Where(service => !service.Id.StartsWith("RelaxKonOS", StringComparison.OrdinalIgnoreCase)
                        && !service.Id.Equals("nginx.service", StringComparison.OrdinalIgnoreCase)
                        && !service.Id.Equals("nginx", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (!IsCurrent()) return;
                if (services.Length == 0)
                {
                    task.ConnectionText = LocalizedText.Get("webservers.service_stop.none");
                    return;
                }

                var title = LocalizedText.Get("webservers.service_stop.review");
                var selected = await ShowOwnedAsync<string>(title, dialog =>
                {
                    var picker = new Avalonia.Controls.ComboBox
                    {
                        ItemsSource = services.Select(service => service.Id).ToArray(),
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                    };
                    var confirm = new Avalonia.Controls.Button
                    {
                        Content = LocalizedText.Get("common.stop"), IsEnabled = false,
                    };
                    picker.SelectionChanged += (_, _) => confirm.IsEnabled = picker.SelectedItem is string;
                    confirm.Click += (_, _) =>
                    {
                        if (picker.SelectedItem is string id) dialog.Close(id);
                    };
                    var cancel = new Avalonia.Controls.Button { Content = LocalizedText.Get("common.cancel") };
                    cancel.Click += (_, _) => dialog.Close(null);
                    return new Avalonia.Controls.StackPanel
                    {
                        Margin = new Avalonia.Thickness(20), Spacing = 16,
                        Children =
                        {
                            new Avalonia.Controls.TextBlock
                            {
                                Text = LocalizedText.Get("webservers.service_stop.confirm"),
                                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                            },
                            picker,
                            new Avalonia.Controls.StackPanel
                            {
                                Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                                Children = { cancel, confirm },
                            },
                        },
                    };
                }, new Size(520, 300));

                if (selected is null || !IsCurrent()
                    || !await broker.RequestGrantAsync(RelaxKonOS.Protocol.Privileged.HostElevationCapability.NativeServiceAction, selected)
                    || !IsCurrent()) return;

                var stopped = await client.StopNativeServiceAsync(selected, default);
                if (IsCurrent()) task.ConnectionText = LocalizedText.Get(stopped
                    ? "webservers.service_stop.stopped" : "webservers.service_stop.failed");
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException
                or InstallationApiException or RelaxKonOsAuthException)
            {
                if (IsCurrent()) task.ConnectionText = LocalizedText.Get("webservers.service_stop.failed");
            }
        }

        async Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null)
        {
            var accepted = false;
            await ShowOwnedAsync<bool>( title, dialog => new ConfirmDialogView
            { DataContext = new ConfirmDialogViewModel(message, value => { accepted = value; dialog.Close(value); }, confirmLabel) }, new Size(560, 280));
            return accepted;
        }
    }

}
