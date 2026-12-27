using RelaxKonOS.Settings.Contracts;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services.WindowLayout;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Client.Apps.Settings.ViewModels;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Shell;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Server.Settings;

Environment.SetEnvironmentVariable("RELAXKONOS_DATA_HOME",
    Path.Combine(Path.GetTempPath(), "rk-workspace-preferences-" + Guid.NewGuid().ToString("N")));

var pinPrefs = WorkspacePreferencesDto.Default with { DesktopDisplay = RelaxKonOS.Protocol.Desktop.DesktopDisplaySettingsDto.Default with { PinnedAppIds = [" sample.app ", "sample.app"], OnlyReadyApplications = true } };
Check(WorkspacePreferencesValidator.TryNormalize(pinPrefs, out var normalizedPins, out _) && normalizedPins!.DesktopDisplay!.PinnedAppIds.SequenceEqual(new[] { "sample.app" }), "Taskbar pin preferences normalize and deduplicate.");
Check(!WorkspacePreferencesValidator.TryNormalize(pinPrefs with { DesktopDisplay = pinPrefs.DesktopDisplay! with { PinnedAppIds = [new string('x', 129)] } }, out _, out var pinField) && pinField == "desktopDisplay.pinnedAppIds", "Taskbar pins reject invalid IDs.");
Check(normalizedPins!.DesktopDisplay!.OnlyReadyApplications, "Readiness filtering survives server preference normalization.");
var readinessJson = JsonSerializer.Serialize(normalizedPins, RelaxKonOsJsonOptions.Default);
Check(JsonSerializer.Deserialize<WorkspacePreferencesDto>(readinessJson, RelaxKonOsJsonOptions.Default)!.DesktopDisplay!.OnlyReadyApplications,
    "Readiness filtering uses the current desktop preference contract.");
await WorkspaceEnvironmentTransportChecks.RunAsync();

// Settings activation must reach the new detail routes without accepting arbitrary pages.
var settingsWindow = new SettingsWindowProbe();
var settingsApp = new RelaxKonOS.App.Settings.SettingsPackageApp();
var packageContext = DispatchProxy.Create<ISettingsPackageProbeContext, SettingsPackageContextProbe>();
var packageProbe = (SettingsPackageContextProbe)(object)packageContext;
packageProbe.Workspace = settingsWindow;
foreach (var route in new[] { "home", "accessibility", "system/preferences", "system/environment", "personalization/colors", "personalization/style", "personalization/layout", "personalization/background", "default-apps" })
    Check(settingsApp.CanHandleActivation(new Uri("relaxkonos://settings/" + route)), $"Settings rejected route '{route}'.");
foreach (var uri in new[] { "relaxkonos://settings/personalization/unknown", "relaxkonos://settings/image-mirrors", "https://settings/home", "relaxkonos://other/home", "relaxkonos://settings/system%2Fenvironment" })
    Check(!settingsApp.CanHandleActivation(new Uri(uri)), $"Settings accepted unsupported activation '{uri}'.");
foreach (var (route, target) in new[]
{
    ("relaxkonos://settings/Personalization/Colors", "personalization/colors"),
    ("relaxkonos://settings/system/environment", "environment dialog"),
    ("relaxkonos://settings/apps/example.App/permissions", "permissions:example.App"),
})
{
    var uri = new Uri(route);
    Check(settingsApp.CanHandleActivation(uri), $"Settings rejected '{route}'.");
    await settingsApp.HandleActivationAsync(packageContext, uri);
    Check(settingsWindow.Target == target, $"Settings dispatched '{route}' to the wrong destination.");
}
await settingsApp.HandleActivationAsync(packageContext, new Uri("https://settings/home"));
Check(settingsWindow.Target == "permissions:example.App", "Settings dispatched an unsupported activation.");

var homeUri = new Uri("relaxkonos://settings/home");
packageProbe.Workspace = null;
try
{
    await settingsApp.HandleActivationAsync(packageContext, homeUri);
    throw new Exception("The Settings package accepted activation without its workspace capability.");
}
catch (InvalidOperationException) { }

AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
// This console harness has no dispatcher loop; async HTTP checks must use the thread pool.
SynchronizationContext.SetSynchronizationContext(null);
using var appearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
var settings = new ShellSettings(appearance);
var session = DispatchProxy.Create<IAuthSession, SessionProxy>();
var identity = (SessionProxy)session;
settings.Apply(WorkspacePreferencesDto.Default with { Revision = 10 });
identity.RefreshOnAcquire = true;
var writes = 0;
using var http = new HttpClient(new AuthenticatedHttpHandler(session)
{
    InnerHandler = new ResponseHandler(async request =>
    {
        var draft = (await request.Content!.ReadFromJsonAsync<WorkspacePreferencesDto>(RelaxKonOsJsonOptions.Default))!;
        Check(draft.Revision == 10 + writes++, "A continuous save reused a stale preference revision after token refresh.");
        Check(request.Headers.Authorization?.Parameter == identity.Tokens.AccessToken, "The refreshed token was not sent.");
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(draft with { Revision = draft.Revision + 1 }, options: RelaxKonOsJsonOptions.Default) };
    })
});
var service = new WorkspaceSettingsService(http, session, settings);
await service.SaveAsync(identity.BaseUrl, "before-refresh", identity.Workspace.Id, settings.ToPreferences());
await service.SaveAsync(identity.BaseUrl, identity.Tokens.AccessToken, identity.Workspace.Id, settings.ToPreferences());
Check(settings.ToPreferences().Revision == 12 && writes == 2, "Saving did not acknowledge both rotated-token revisions.");
foreach (var switchOnRetry in new[] { false, true })
{
    var isolatedSession = DispatchProxy.Create<IAuthSession, SessionProxy>();
    var isolatedIdentity = (SessionProxy)isolatedSession;
    var acquisitions = 0;
    var dispatched = 0;
    isolatedIdentity.OnAcquire = () =>
    {
        if (++acquisitions == (switchOnRetry ? 2 : 1)) isolatedIdentity.Session = isolatedIdentity.Session with { };
    };
    using var isolatedHttp = new HttpClient(new AuthenticatedHttpHandler(isolatedSession)
    { InnerHandler = new ResponseHandler(_ => { dispatched++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)); }) });
    try { await isolatedHttp.GetAsync("http://localhost:12345/test"); throw new Exception("New login was allowed to dispatch an old request."); }
    catch (InvalidOperationException) { }
    Check(dispatched == (switchOnRetry ? 1 : 0), "A same-id new login reached the initial/retry transport.");
}
var boundSession = DispatchProxy.Create<IAuthSession, SessionProxy>();
var boundIdentity = (SessionProxy)boundSession;
var boundAcquisitions = 0;
boundIdentity.OnAcquire = () => boundAcquisitions++;
using var boundRequest = new HttpRequestMessage(HttpMethod.Post, "http://localhost:12345/test");
AuthenticatedHttpHandler.BindLogin(boundRequest, boundSession);
boundIdentity.Session = boundIdentity.Session with { };
using var boundHttp = new HttpClient(new AuthenticatedHttpHandler(boundSession)
{ InnerHandler = new ResponseHandler(_ => throw new Exception("Stale bound request reached transport.")) });
try { await boundHttp.SendAsync(boundRequest); throw new Exception("Stale bound request was accepted."); }
catch (InvalidOperationException) { }
Check(boundAcquisitions == 0, "Stale request binding acquired the new login's token.");

// Exercise the actual settings page with real built-in descriptors, including their local
// implementation versions. A synthetic ID-only request would miss the original 400 bug.
var previousServices = RelaxKonOS.Client.App.Services;
using var provider = new ServiceCollection()
    .AddSingleton(new LocalizationService(settings, new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)))).BuildServiceProvider();
{
    typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, provider);
    var submissions = new List<WorkspacePreferencesDto>();
    var catalog = new TestShellCatalog();
    TaskCompletionSource<bool>? pendingShell = null;
    using var personalization = new PersonalizationPageViewModel(settings,
        new RelaxKonOS.App.Settings.Views.SettingsPackagePresentation(), () => submissions.Add(settings.ToPreferences()),
        catalog, new SystemStyleRegistry(), id => pendingShell?.Task ??
            Task.FromResult(catalog.TryGet(id, out var requested) && settings.SelectShell(requested)));
    var page = personalization.Editor;
    using var colorsDetail = new PersonalizationColorsPageViewModel(settings, personalization);
    using var backgroundDetail = new PersonalizationBackgroundPageViewModel(settings, personalization);
    Check(ReferenceEquals(colorsDetail.Editor, backgroundDetail.Editor), "Personalization details created separate preference editors.");
    var detailWrites = submissions.Count;
    colorsDetail.Editor.Theme = colorsDetail.Editor.Theme == RelaxKonOS.Protocol.Desktop.ThemeKind.Dark
        ? RelaxKonOS.Protocol.Desktop.ThemeKind.Light : RelaxKonOS.Protocol.Desktop.ThemeKind.Dark;
    Check(submissions.Count == detailWrites + 1 && backgroundDetail.Editor.Theme == page.Theme,
        "A detail edit did not use the shared save callback and editor state.");
    settings.SelectShell(TestShellCatalog.External);
    pendingShell = new TaskCompletionSource<bool>();
    var beforeFailure = submissions.Count;
    page.ConfirmResetAsync = _ => Task.FromResult(false);
    page.ResetLayoutCommand.Execute(null);
    Check(!page.IsSwitchingShell && page.SelectedShellId == TestShellCatalog.External.Id && submissions.Count == beforeFailure,
        "Cancelling layout reset started an activation.");
    page.ConfirmResetAsync = intent => Task.FromResult(intent.Group == PreferenceResetGroup.Layout &&
        intent.Changes.Single().LabelKey == "settings.shell" && intent.Revision == settings.PreferencesRevision);
    page.ResetLayoutCommand.Execute(null);
    Check(page.IsSwitchingShell && !page.ResetLayoutCommand.CanExecute(null) &&
        settings.SelectedShellId == TestShellCatalog.External.Id && submissions.Count == beforeFailure,
        "A pending desktop activation must not publish an unverified layout.");
    pendingShell.SetResult(false);
    pendingShell = null;
    Check(!page.IsSwitchingShell && page.SelectedShellId == TestShellCatalog.External.Id && submissions.Count == beforeFailure,
        "A rejected desktop activation must restore the previous choice without submitting.");
    Check(page.LayoutError != null && page.RetryLayoutCommand.CanExecute(null), "The rejected choice must be retryable.");
    catalog.SetWindowsAvailable(false);
    Check(!page.CanRetryLayout && !page.RetryLayoutCommand.CanExecute(null), "Removed layouts cannot be retried.");
    page.RetryLayoutCommand.Execute(null);
    Check(submissions.Count == beforeFailure && settings.SelectedShellId == TestShellCatalog.External.Id,
        "A stale retry must not change the workspace.");
    catalog.SetWindowsAvailable(true);
    page.RetryLayoutCommand.Execute(null);
    Check(page.LayoutError is null && !page.CanRetryLayout && submissions.Count == beforeFailure + 1 &&
        settings.SelectedShellId == BuiltInShells.Windows.Id, "A successful retry must save only the applied layout.");
    page.SelectedShellId = BuiltInShells.Windows.Id;
    Check(page.LayoutError is null && submissions.Count == beforeFailure + 1, "Selecting the active layout is not a failure.");

    foreach (var descriptor in BuiltInShells.All)
    {
        page.SelectedShellId = descriptor.Id;
        var submitted = JsonSerializer.Deserialize<WorkspacePreferencesDto>(
            JsonSerializer.Serialize(submissions.Last(), RelaxKonOsJsonOptions.Default), RelaxKonOsJsonOptions.Default)!;
        Check(WorkspacePreferencesValidator.TryNormalize(submitted, out _, out _),
            $"Selecting built-in desktop '{descriptor.Id}' produced preferences rejected by the server.");
        Check(submitted.DesktopExperience!.Shell is { PackageId: null, PackageVersion: null },
            "A built-in desktop submitted external package metadata.");
        var before = submissions.Count;
        page.SelectedShellId = descriptor.Id;
        Check(submissions.Count == before, "Selecting the same desktop submitted another write.");
        page.Theme = page.Theme == RelaxKonOS.Protocol.Desktop.ThemeKind.Dark
            ? RelaxKonOS.Protocol.Desktop.ThemeKind.Light : RelaxKonOS.Protocol.Desktop.ThemeKind.Dark;
        page.WallpaperIndex = (page.WallpaperIndex + 1) % settings.Wallpapers.Count;
        Check(WorkspacePreferencesValidator.TryNormalize(submissions.Last(), out _, out _),
            "Changing color and wallpaper after switching desktops produced invalid preferences.");
    }
    page.SelectedShellId = TestShellCatalog.External.Id;
    Check(settings.ShellSelection is { PackageId: "example.desktop", PackageVersion: "2.3.4" },
        "Selecting an external desktop lost its package identity.");
    settings.SelectedShellId = BuiltInShells.Windows.Id;
    Check(settings.ShellSelection is { PackageId: null, PackageVersion: null },
        "Changing a shell ID carried the previous desktop's package metadata into the new choice.");
    settings.ShellSelection = new ShellSelectionDto(BuiltInShells.Windows.Id, packageVersion: "1.0.0");
    page.SelectedShellId = BuiltInShells.Windows.Id;
    Check(settings.ShellSelection is { PackageId: null, PackageVersion: null }
        && WorkspacePreferencesValidator.TryNormalize(submissions.Last(), out _, out _),
        "Explicitly reselecting a desktop did not replace invalid local package metadata.");
    var beforeAccent = submissions.Count;
    page.AccentInput = "invalid";
    Check(page.AccentInput == "invalid" && page.HasAccentError && submissions.Count == beforeAccent,
        "An invalid accent edit did not stay in the editor or attempted a save.");
    page.AccentInput = "#123456";
    Check(!page.HasAccentError && page.PalettePreview.AccentValue == "#123456"
        && submissions.Count == beforeAccent + 1 && settings.Appearance.AccentOverride == "#123456",
        "The corrected accent did not update the preview and the host preference together.");
    settings.HasCompletedFirstTimeSetup = true;
    settings.PinnedAppIds = ["sample.app"];
    var previousPalette = settings.Appearance.PaletteId;
    page.ConfirmResetAsync = intent => Task.FromResult(intent.Group == PreferenceResetGroup.Accent &&
        intent.Changes.Single() is { LabelKey: "settings.accent", Before: "#123456" });
    page.ResetAccentCommand.Execute(null);
    var reset = submissions.Last();
    Check(submissions.Count == beforeAccent + 2 && reset.DesktopExperience!.Appearance.AccentOverride is null &&
        reset.DesktopExperience.Appearance.PaletteId == previousPalette && reset.DesktopDisplay!.HasCompletedFirstTimeSetup &&
        reset.DesktopDisplay.PinnedAppIds.SequenceEqual(["sample.app"]), "Accent reset changed unrelated preferences.");
    page.ResetAccentCommand.Execute(null);
    Check(submissions.Count == beforeAccent + 2, "Resetting a default accent wrote another revision.");
}

// A completed response must not update the new login, even if its workspace is unchanged.
using var switchedHttp = new HttpClient(new ResponseHandler(request =>
{
    identity.Session = identity.Session with { Id = Guid.NewGuid() };
    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(WorkspacePreferencesDto.Default with { Revision = 13 }, options: RelaxKonOsJsonOptions.Default)
    });
}));
await ExpectSessionRejection(() => new WorkspaceSettingsService(switchedHttp, session, settings).SaveAsync(
    identity.BaseUrl, identity.Tokens.AccessToken, identity.Workspace.Id, settings.ToPreferences()));
Check(settings.ToPreferences().Revision == 12, "An old login response changed the new login's revision.");

static async Task ExpectSessionRejection(Func<Task> send)
{
    try { await send(); }
    catch (InvalidOperationException) { return; }
    throw new Exception("Request or result accepted after a workspace change.");
}

using var foreignHttp = new HttpClient(new AuthenticatedHttpHandler(session)
{ InnerHandler = new ResponseHandler(_ => throw new Exception("Foreign or observer request reached the network.")) });
var acquired = 0;
identity.OnAcquire = () => acquired++;
var token = identity.Tokens.AccessToken;
var workspaceId = identity.Workspace.Id;
await ExpectSessionRejection(() => new WorkspaceSettingsService(foreignHttp, session, settings).SaveAsync(
    "http://different-service.invalid/", token, workspaceId, settings.ToPreferences()));
Check(settings.ToPreferences().Revision == 12, "A request for another service changed the current preference revision.");
var layout = new WindowLayoutClient(foreignHttp, session);
var wallpaper = new WorkspaceWallpaperClient(foreignHttp, session);
var terminal = new TerminalSettingsClient(foreignHttp, session, new PresentationSettingsChanges());
await ExpectSessionRejection(() => layout.GetAsync(identity.BaseUrl, token, Guid.NewGuid()));
await ExpectSessionRejection(() => wallpaper.DownloadAsync(identity.BaseUrl, "old-login", workspaceId, "blob"));
await ExpectSessionRejection(() => terminal.GetAsync("http://different-service.invalid/", token, workspaceId));
identity.Role = DeviceRole.Observer;
await ExpectSessionRejection(() => layout.SaveAsync(identity.BaseUrl, token, workspaceId, new(WorkspaceWindowLayoutDto.Default, 1)));
await ExpectSessionRejection(() => wallpaper.UploadAsync(identity.BaseUrl, token, workspaceId, 12, Stream.Null, "a.png"));
await ExpectSessionRejection(() => terminal.SaveAsync(identity.BaseUrl, token, workspaceId, new(TerminalSettingsDto.Default, 1)));
Check(acquired == 0, "Foreign or observer write acquired a fresh token.");
identity.OnAcquire = null;
identity.Role = DeviceRole.Controller;
var published = 0;
var changes = new PresentationSettingsChanges();
changes.TerminalSaved += (_, _, _) => published++;
using var terminalHttp = new HttpClient(new ResponseHandler(_ =>
{
    identity.Session = identity.Session with { };
    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new WorkspaceSettingsSnapshot<TerminalSettingsDto>(TerminalSettingsDto.Default, 2, 2),
            options: RelaxKonOsJsonOptions.Default)
    });
}));
await ExpectSessionRejection(() => new TerminalSettingsClient(terminalHttp, session, changes)
    .SaveAsync(identity.BaseUrl, token, workspaceId, new(TerminalSettingsDto.Default, 1)));
Check(published == 0, "Stale terminal response was published to a new login.");
Console.WriteLine("PASS preferences, layouts, wallpaper and terminal target checks before token acquisition and after login change.");

typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, previousServices);

// Non-ProblemDetails bodies and inconsistent body statuses must retain the actual HTTP status.
foreach (var body in new[] { "{\"message\":\"do not log private content\"}", "{\"title\":\"rejected\",\"status\":200}" })
{
    using var rejectedHttp = new HttpClient(new ResponseHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
    {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
    })));
    try
    {
        await new WorkspaceSettingsService(rejectedHttp, session, settings).SaveAsync(identity.BaseUrl, identity.Tokens.AccessToken,
            identity.Workspace.Id, settings.ToPreferences());
        throw new Exception("Invalid preferences were accepted.");
    }
    catch (RelaxKonOsAuthException exception) { Check(exception.Status == 400, "HTTP rejection lost its status."); }
}

var diagnosticPath = Path.Combine(ClientDataPaths.Root, "logs", $"workspace-preferences-{DateTime.UtcNow:yyyyMMdd}.jsonl");
var diagnosticEntries = File.ReadLines(diagnosticPath).Where(line => line.Contains(identity.Workspace.Id.ToString())).ToArray();
Check(diagnosticEntries.Length == 4 && diagnosticEntries.Count(line => line.Contains("\"httpStatus\":400")) == 2, "Rejected settings did not produce automatic client diagnostics.");
foreach (var entry in diagnosticEntries)
{
    var parsed = JsonSerializer.Deserialize<JsonElement>(entry);
    var status = parsed.GetProperty("httpStatus");
    Check(parsed.GetProperty("revision").GetInt64() == 12 && (status.ValueKind == JsonValueKind.Null
        ? parsed.GetProperty("failure").GetString() == "Session" : status.GetInt32() == 400),
        "Client diagnostics lost the session failure, status or expected revision.");
    Check(!entry.Contains("do not log private content") && !entry.Contains("before-refresh") && !entry.Contains(identity.Tokens.AccessToken),
        "Client diagnostics retained a token or response body.");
}

foreach (var (exception, failure, state) in new (Exception, PreferencesSaveFailure, PreferencesSaveState)[]
{
    (Problem(400), PreferencesSaveFailure.InvalidSettings, PreferencesSaveState.Failed),
    (Problem(428), PreferencesSaveFailure.ReloadRequired, PreferencesSaveState.Failed),
    (Problem(401), PreferencesSaveFailure.Session, PreferencesSaveState.Failed),
    (Problem(503), PreferencesSaveFailure.Server, PreferencesSaveState.Failed),
    (new HttpRequestException("private connection information"), PreferencesSaveFailure.Network, PreferencesSaveState.Failed),
    (Problem(409), PreferencesSaveFailure.Conflict, PreferencesSaveState.Conflict),
})
{
    using var editor = new WorkspacePreferencesEditor(new EditorService((_, _) => Task.FromException<WorkspacePreferencesDto>(exception)), session, new DefaultAppRegistry());
    editor.Schedule(settings.ToPreferences(), null);
    await Until(() => editor.State != PreferencesSaveState.Saving);
    Check(editor.HasDraft && editor.State == state && editor.Failure == failure, "Failure classification or retained draft is incorrect.");
}

var first = new TaskCompletionSource<WorkspacePreferencesDto>(TaskCreationOptions.RunContinuationsAsynchronously);
var second = new TaskCompletionSource<WorkspacePreferencesDto>(TaskCreationOptions.RunContinuationsAsynchronously);
var attempts = 0;
using (var editor = new WorkspacePreferencesEditor(new EditorService((_, _) => ++attempts == 1 ? first.Task : second.Task), session, new DefaultAppRegistry()))
{
    editor.Schedule(settings.ToPreferences(), null);
    await Until(() => attempts == 1);
    editor.Retry();
    await Until(() => attempts == 2);
    first.SetException(Problem(500));
    await Task.Delay(50);
    Check(editor.State == PreferencesSaveState.Saving && editor.HasDraft, "A canceled request overwrote the retry's state.");
    second.SetResult(settings.ToPreferences() with { Revision = 13, PersistedRevision = 13 });
    await Until(() => editor.State == PreferencesSaveState.Saved);
    Check(!editor.HasDraft, "A successful retry retained the old draft.");
}
Console.WriteLine("Workspace preferences checks passed: real settings-page layout changes followed by color/wallpaper edits, built-in ID-only intent, external package identity, real token refresh, consecutive saves, login isolation, HTTP error status, retained drafts, classified failures, stale retry completion.");

static RelaxKonOsAuthException Problem(int status) => new(new("about:blank", "rejected", status, null, null));
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task Until(Func<bool> condition)
{
    for (var i = 0; i < 500; i++) { if (condition()) return; await Task.Delay(10); }
    throw new Exception("Timed out waiting for preference editor state.");
}

public interface ISettingsPackageProbeContext : RelaxKonOS.AppSDK.IExternalAppContext, RelaxKonOS.Settings.Contracts.ISettingsPackageContext;

public class SettingsPackageContextProbe : DispatchProxy
{
    public RelaxKonOS.Settings.Contracts.ISettingsWindow? Workspace { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_AppId" => RelaxKonOS.App.Settings.SettingsPackageApp.Id,
        "get_SettingsWindow" => Workspace,
        _ => throw new NotSupportedException(method?.Name),
    };
}

sealed class SettingsWindowProbe : RelaxKonOS.Settings.Contracts.ISettingsWindow
{
    public string? Target { get; private set; }
    public void Open(RelaxKonOS.Settings.Contracts.ISettingsPackagePresentation dialogs,
        RelaxKonOS.Settings.Contracts.ISettingsNavigationState navigation,
        Func<RelaxKonOS.Settings.Contracts.ISettingsWorkspace, RelaxKonOS.WindowManager.ManagedWindow> showWorkspace) =>
        Target = "window";
    public void Navigate(string route) => Target = route;
    public void OpenEnvironment() => Target = "environment dialog";
    public void OpenApplicationPermissions(string appId) => Target = $"permissions:{appId}";
}

public class SessionProxy : DispatchProxy
{
    public Action? OnAcquire;
    public RelaxKonOS.Protocol.Identity.UserDto User = new(Guid.NewGuid(), "test", RelaxKonOS.Protocol.Common.HostPlatformKind.Windows, "test", DateTimeOffset.UtcNow, null);
    public string BaseUrl = "http://localhost:12345/";
    public AuthTokens Tokens = new("before-refresh", "refresh", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
    public WorkspaceDto Workspace = new(Guid.NewGuid(), Guid.NewGuid(), "test", WorkspaceState.Running, DateTimeOffset.UtcNow, null);
    public readonly DeviceDto Device = new(Guid.NewGuid(), "test", "windows", "1", null);
    public DeviceRole Role = DeviceRole.Controller;
    public SessionDto Session;
    public SessionProxy() => Session = new(Guid.NewGuid(), Workspace.Id, Device.Id, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
        SessionStatus.Active, User.Id, "test", DateTimeOffset.UtcNow);
    public bool RefreshOnAcquire;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "GetAccessTokenAsync")
        {
            OnAcquire?.Invoke();
            if (RefreshOnAcquire) { Tokens = Tokens with { AccessToken = Guid.NewGuid().ToString() }; RefreshOnAcquire = false; }
            return Task.FromResult<string?>(Tokens.AccessToken);
        }
        return method.Name switch
        {
            "get_State" => AuthSessionState.Authenticated,
            "get_ServiceId" => "stable-service",
            "get_EffectiveBaseUrl" => BaseUrl,
            "get_Tokens" => Tokens,
            "get_CurrentUser" => User,
            "get_CurrentDevice" => Device,
            "get_AssignedRole" => Role,
            "get_CurrentWorkspace" => Workspace,
            "get_CurrentSession" => Session,
            "get_CurrentServer" => new ServerDescriptorDto(HostPlatformKind.Windows, []),
            "add_StateChanged" or "remove_StateChanged" => null,
            _ => throw new NotSupportedException(method.Name)
        };
    }
}
sealed class ResponseHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
}
sealed class EditorService(Func<WorkspacePreferencesDto, CancellationToken, Task<WorkspacePreferencesDto>> save) : IWorkspaceSettingsService
{
    public Task<WorkspacePreferencesDto> SaveAsync(string url, string token, Guid workspace, WorkspacePreferencesDto preferences, CancellationToken ct = default) => save(preferences, ct);
    public Task<WorkspacePreferencesDto> GetAsync(string url, string token, Guid workspace, CancellationToken ct = default) => throw new NotSupportedException();
}

sealed class TestShellCatalog : IShellCatalog
{
    public static readonly ShellDescriptor External = new("example.desktop", "Example desktop", "2.3.4",
        ShellSourceKind.ExternalPackage, ShellCapabilities.All, "example.desktop");
    public IReadOnlyList<ShellDescriptor> Available { get; private set; } = [.. BuiltInShells.All, External];
    public event EventHandler? Changed;
    public void SetWindowsAvailable(bool available)
    {
        Available = [.. BuiltInShells.All.Where(shell => available || shell.Id != BuiltInShells.Windows.Id), External];
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public bool TryGet(string id, out ShellDescriptor descriptor)
    {
        descriptor = Available.FirstOrDefault(candidate => candidate.Id == id)!;
        return descriptor is not null;
    }
}
