using RelaxKonOS.AppSDK;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Client.Services.Installation;

public sealed class InstallationClient(HttpClient http, IAuthSession session, IHttpClientFactory? httpClients = null) : IInstallationPackageOperations
{
    private readonly WorkspaceRequest.Window _window = new(session);
    private void VerifySession(bool control = false)
    {
        WorkspaceRequest.CaptureAccessCheck()?.Invoke();
        if (!_window.Current(control))
            throw new InstallationApiException("installation.signed_out", HttpStatusCode.Unauthorized);
    }
    private const long MaximumHostPackageBytes = 128L * 1024 * 1024;
    public Task<InstallationOperationDto?> StartAsync(InstallationServiceId service, InstallationOperationKind kind, object options, string key, CancellationToken ct)
        => SendAsync<InstallationOperationDto>(HttpMethod.Post, InstallationApiRoutes.Start(service, kind), options, key, ct);
    public Task<InstallationOperationDto?> GetAsync(Guid id, CancellationToken ct) => SendAsync<InstallationOperationDto>(HttpMethod.Get, InstallationApiRoutes.Operation(id), null, null, ct);
    public Task<InstallationOperationDto?> GetActiveAsync(InstallationServiceId service, CancellationToken ct) => SendAsync<InstallationOperationDto>(HttpMethod.Get, InstallationApiRoutes.Active(service), null, null, ct);
    public Task<InstallationFileReferenceDto?> CreateFileReferenceAsync(InstallationServiceId service, string path, CancellationToken ct) =>
        SendAsync<InstallationFileReferenceDto>(HttpMethod.Post, InstallationApiRoutes.FileReference(service), new CreateInstallationFileReferenceRequest(path), Guid.NewGuid().ToString("N"), ct);
    public async Task<InstallationFileReferenceDto?> UploadPackageAsync(InstallationServiceId service, string fileName, Stream content, CancellationToken ct)
    {
        VerifySession(control: true);
        ct.ThrowIfCancellationRequested();
        using var form = new MultipartFormDataContent();
        using var package = new StreamContent(content);
        form.Add(package, "package", Path.GetFileName(fileName));
        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(new Uri(_window.Origin!), InstallationApiRoutes.Package(service).TrimStart('/'))) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1), ct: ct));
        VerifySession(control: true);
        return await ReadResponseAsync<InstallationFileReferenceDto>(request, ct);
    }
    public async Task<InstallationFileReferenceDto?> DownloadAndUploadPackageAsync(InstallationServiceId service, string url,
        string fileName, CancellationToken ct)
    {
        VerifySession(control: true);
        ct.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps)
            throw new InstallationApiException("installation.host_download_failed", HttpStatusCode.BadRequest);
        var temporary = Path.Combine(Path.GetTempPath(), "relaxkonos-install-" + Guid.NewGuid().ToString("N") + ".package");
        try
        {
            using var downloader = httpClients?.CreateClient("InstallationHostDownload")
                ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(15) };
            using var response = await DownloadHttpsAsync(downloader, source, ct);
            VerifySession(control: true);
            if (!response.IsSuccessStatusCode) throw new InstallationApiException("installation.host_download_failed", response.StatusCode);
            if (response.Content.Headers.ContentLength is > MaximumHostPackageBytes)
                throw new InstallationApiException("installation.host_download_failed", HttpStatusCode.RequestEntityTooLarge);
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, ct);
                    VerifySession(control: true);
                    if (read == 0) break;
                    total += read;
                    if (total > MaximumHostPackageBytes)
                        throw new InstallationApiException("installation.host_download_failed", HttpStatusCode.RequestEntityTooLarge);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            await using var staged = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await UploadPackageAsync(service, fileName, staged, ct);
        }
        catch (InstallationApiException) { throw; }
        catch (HttpRequestException) { throw new InstallationApiException("installation.host_download_failed", HttpStatusCode.BadGateway); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    internal async Task<RelaxKonOS.Protocol.ProcessGuardian.NativeServiceDto[]> ListNativeServicesAsync(CancellationToken ct) =>
        await SendAsync<RelaxKonOS.Protocol.ProcessGuardian.NativeServiceDto[]>(HttpMethod.Get,
            RelaxKonOS.Protocol.ProcessGuardian.ProcessGuardianApiRoutes.Services, null, null, ct) ?? [];

    internal async Task<bool> StopNativeServiceAsync(string id, CancellationToken ct)
    {
        var route = RelaxKonOS.Protocol.ProcessGuardian.ProcessGuardianApiRoutes.ServiceAction
            .Replace("{id}", Uri.EscapeDataString(id)).Replace("{action}", "stop");
        var result = await SendAsync<RelaxKonOS.Protocol.ProcessGuardian.GuardianOperationResult>(
            HttpMethod.Post, route, new RelaxKonOS.Protocol.ProcessGuardian.NativeServiceActionRequest(true), null, ct);
        return result?.Success == true;
    }

    public Task<InstallationOperationDto?> CancelAsync(Guid id, CancellationToken ct) => SendAsync<InstallationOperationDto>(HttpMethod.Post, InstallationApiRoutes.Cancel(id), null, Guid.NewGuid().ToString("N"), ct);
    public static HostElevationCapability ElevationCapability(InstallationServiceId service) => service switch
        {
            InstallationServiceId.Smb => HostElevationCapability.SmbInstall, InstallationServiceId.Nginx => HostElevationCapability.NginxInstall,
            InstallationServiceId.Frp => HostElevationCapability.FrpInstall, InstallationServiceId.Mihomo => HostElevationCapability.MihomoInstall,
            InstallationServiceId.Git => HostElevationCapability.GitPackageInstall, InstallationServiceId.Docker => HostElevationCapability.DockerInstall,
            InstallationServiceId.Squid => HostElevationCapability.ProxyServiceAction,
            InstallationServiceId.PostgreSql or InstallationServiceId.MySql => HostElevationCapability.NativeServiceAction,
            InstallationServiceId.PostgreSqlAccounts or InstallationServiceId.MySqlAccounts => HostElevationCapability.DatabaseAccountsManage,
            InstallationServiceId.PostgreSqlAdminRecovery or InstallationServiceId.MySqlAdminRecovery => HostElevationCapability.DatabaseAdminRecovery,
            InstallationServiceId.PostgreSqlRemoteAccess or InstallationServiceId.MySqlRemoteAccess => HostElevationCapability.DatabaseRemoteAccess,
            InstallationServiceId.PostgreSqlMaintenance or InstallationServiceId.MySqlMaintenance => HostElevationCapability.DatabaseMaintenance,
            InstallationServiceId.PostgreSqlBackupAutomation => HostElevationCapability.DatabaseBackupAutomation,
            InstallationServiceId.Tailscale => HostElevationCapability.HostNetworkChange,
            InstallationServiceId.SingBox => HostElevationCapability.SingBoxInstall, _ => throw new ArgumentOutOfRangeException(nameof(service))
        };
    private async Task<T?> SendAsync<T>(HttpMethod method, string route, object? body, string? key, CancellationToken ct)
    {
        VerifySession(method != HttpMethod.Get);
        using var request = new HttpRequestMessage(method, new Uri(new Uri(_window.Origin!), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1), ct: ct));
        VerifySession(method != HttpMethod.Get);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        return await ReadResponseAsync<T>(request, ct);
    }

    private async Task<T?> ReadResponseAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var access = WorkspaceRequest.CaptureAccessCheck();
        var write = request.Method != HttpMethod.Get;
        VerifySession(write);
        if (string.IsNullOrWhiteSpace(request.Headers.Authorization?.Parameter))
            throw new InstallationApiException("installation.signed_out", HttpStatusCode.Unauthorized);
        AuthenticatedHttpHandler.BindLogin(request, session, () =>
        {
            access?.Invoke();
            return _window.Current(write);
        });
        if (write) AuthenticatedHttpHandler.PreventReplay(request);
        request.Options.Set(Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
        using var response = await http.SendAsync(request, ct);
        VerifySession(write);
        ct.ThrowIfCancellationRequested();
        if (response.StatusCode == HttpStatusCode.NotFound && request.Method == HttpMethod.Get) return default;
        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadExceptionAsync(response, ct);
            VerifySession(write);
            ct.ThrowIfCancellationRequested();
            throw error;
        }
        var result = await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct);
        VerifySession(write);
        ct.ThrowIfCancellationRequested();
        return result;
    }
    private static async Task<InstallationApiException> ReadExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var code = "installation.connection_unavailable";
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (json.RootElement.TryGetProperty("problemCode", out var problem)) code = problem.GetString() ?? code;
        }
        catch (JsonException) { }
        return new InstallationApiException(code, response.StatusCode);
    }
    private async Task<HttpResponseMessage> DownloadHttpsAsync(HttpClient client, Uri source, CancellationToken ct)
    {
        var current = source;
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            VerifySession(control: true);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!IsRedirect(response.StatusCode)) return response;
            var location = response.Headers.Location;
            var next = location is null ? null : location.IsAbsoluteUri ? location : new Uri(current, location);
            response.Dispose();
            if (next is null || next.Scheme != Uri.UriSchemeHttps)
                throw new InstallationApiException("installation.host_download_failed", HttpStatusCode.BadGateway);
            current = next;
        }
        throw new InstallationApiException("installation.host_download_failed", HttpStatusCode.BadGateway);
    }
    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
        or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
