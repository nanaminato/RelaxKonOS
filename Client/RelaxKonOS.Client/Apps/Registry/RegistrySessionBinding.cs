using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Apps.Registry;

internal sealed class RegistrySessionBinding(IAuthSession session)
{
    private readonly SessionDto? _login = session.CurrentSession;
    private readonly string? _service = session.ServiceId;
    private readonly Guid? _workspace = session.CurrentWorkspace?.Id;
    private readonly Guid? _device = session.CurrentDevice?.Id;
    public string? Origin { get; } = session.EffectiveBaseUrl;
    public Guid? Actor { get; } = session.CurrentUser?.Id;

    private bool Current() => session.State == AuthSessionState.Authenticated && Actor is not null &&
        session.CurrentUser?.Id == Actor && ReferenceEquals(_login, session.CurrentSession)
        && session.ServiceId == _service && session.EffectiveBaseUrl == Origin
        && session.CurrentWorkspace?.Id == _workspace && session.CurrentDevice?.Id == _device;

    public void Check(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        WorkspaceRequest.CaptureAccessCheck()?.Invoke();
        if (!Current()) throw new InvalidOperationException("The registry session changed. Reopen the registry editor.");
    }

    public void Bind(HttpRequestMessage request)
    {
        Check();
        var access = WorkspaceRequest.CaptureAccessCheck();
        AuthenticatedHttpHandler.BindLogin(request, session, () => { access?.Invoke(); return Current(); });
        request.Options.Set(Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
        if (request.Method != HttpMethod.Get) AuthenticatedHttpHandler.PreventReplay(request);
    }
}
