using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.ServerModule.Proxy.Contracts;

namespace RelaxKonOS.Server.Proxy;

public interface IProxySubscriptionService
{
    Task<IReadOnlyList<ProxySubscriptionDto>> ListAsync(CancellationToken cancellationToken);
    Task<ProxySubscriptionDto> ImportAsync(ImportProxySubscriptionRequest request, Func<Task<bool>> canCommit, CancellationToken cancellationToken);
    Task<ProxySubscriptionContentDto?> GetContentAsync(Guid subscriptionId, CancellationToken cancellationToken);
    Task<ProxySubscriptionDownloadOptionsDto> GetDownloadOptionsAsync(CancellationToken cancellationToken);
}

/// <summary>Subscription coordinator. URLs stay inside the protected repository and are never logged or returned.</summary>
public sealed class ProxySubscriptionService(
    IProxySubscriptionRepository subscriptions,
    IProxyProfileRepository profiles,
    IProxyConfigurationTransactionService configurations,
    IProxySubscriptionDownloader downloader, ProxyRecordRemoval removal) : IProxySubscriptionService
{
    public Task<IReadOnlyList<ProxySubscriptionDto>> ListAsync(CancellationToken cancellationToken) => subscriptions.ListAsync(cancellationToken);

    public async Task<ProxySubscriptionDto> ImportAsync(ImportProxySubscriptionRequest request, Func<Task<bool>> canCommit, CancellationToken cancellationToken)
    {
        if (!await canCommit()) throw new ProxySubscriptionException(ProxyProblemCodes.PermissionDenied);
        var source = await downloader.DownloadAsync(request.Url, request.DownloadRoute, cancellationToken);
        var name = NormalizeName(request.Name, source.Uri);
        ProxyProfileDto profile;
        try { profile = await profiles.UpsertAsync(null, name, MihomoEngine.Id, null, canCommit, cancellationToken); }
        catch (ProxyProfileValidationException error) { throw new ProxySubscriptionException(error.ProblemCode); }
        try
        {
            var problem = await configurations.StoreAsync(profile.Id, source.Content, cancellationToken, canPublish: canCommit);
            if (!string.IsNullOrEmpty(problem)) throw new ProxySubscriptionException(problem);
            return await subscriptions.CreateAsync(name, profile.Id, source.Uri.AbsoluteUri, request.DownloadRoute, canCommit, cancellationToken);
        }
        catch
        {
            await removal.RollbackImportAsync(profile);
            throw;
        }
    }

    public async Task<ProxySubscriptionContentDto?> GetContentAsync(Guid subscriptionId, CancellationToken cancellationToken)
    {
        var record = await subscriptions.GetAsync(subscriptionId, cancellationToken);
        if (record is null) return null;
        var content = await configurations.ReadStoredAsync(record.Subscription.ProfileId, cancellationToken);
        return content is null ? null : new ProxySubscriptionContentDto(subscriptionId, content, record.Subscription.LastUpdatedAt ?? record.Subscription.CreatedAt);
    }

    public Task<ProxySubscriptionDownloadOptionsDto> GetDownloadOptionsAsync(CancellationToken cancellationToken) =>
        downloader.GetDownloadOptionsAsync(cancellationToken);

    private static string NormalizeName(string? requestedName, Uri source)
    {
        var name = string.IsNullOrWhiteSpace(requestedName)
            ? source.Host + " · " + Guid.NewGuid().ToString("N")[..6]
            : requestedName.Trim();
        if (name.Length is 0 or > 128 || name.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        return name;
    }
}

internal sealed class ProxySubscriptionActions(IProxySubscriptionRepository subscriptions,
    IProxyConfigurationTransactionService configurations, IProxySubscriptionDownloader downloader) : IProxySubscriptionActions
{
    public async Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct) =>
        (await subscriptions.ListAsync(ct)).Select(item => item.Id).ToArray();

    public async Task<ProxySubscriptionTarget?> FindAsync(Guid subscriptionId, CancellationToken ct)
    {
        var record = await subscriptions.GetAsync(subscriptionId, ct);
        if (record is null) return null;
        return new ProxySubscriptionTarget(record.Subscription.ProfileId, record.Subscription.IsActive, async (normalizer, token) =>
            (await downloader.DownloadAsync(record.Url, record.DownloadRoute, token, normalizer)).Content);
    }

    public Task<string?> StoreAsync(Guid profileId, string content, ProxySubscriptionRefresh? refresh, CancellationToken ct) =>
        configurations.StoreAsync(profileId, content, ct, refresh is { } draft
            ? new ProxyQueuedDraftRefresh(draft.SubscriptionId, draft.OperationId, draft.RetrievedAt) : null);

    public Task<string?> ActivateAsync(Guid profileId, Guid subscriptionId, Guid operationId, CancellationToken ct) =>
        configurations.ActivateStoredAsync(profileId, null, ct, activation: new ProxyQueuedSubscriptionActivation(operationId, subscriptionId));

    public Task<string?> PublishRefreshAsync(Guid profileId, string content, ProxySubscriptionRefresh refresh, CancellationToken ct) =>
        configurations.ActivateStoredAsync(profileId, null, ct,
            new ProxyQueuedSubscriptionRefresh(refresh.OperationId, new MihomoSubscriptionRefresh(refresh.SubscriptionId, refresh.RetrievedAt), content));
}

public interface IProxySubscriptionDownloader
{
    Task<ProxySubscriptionDownload> DownloadAsync(string url, ProxySubscriptionDownloadRoute downloadRoute, CancellationToken cancellationToken,
        IProxySubscriptionNormalizer? normalizer = null);
    Task<ProxySubscriptionDownloadOptionsDto> GetDownloadOptionsAsync(CancellationToken cancellationToken);
}

public sealed record ProxySubscriptionDownload(Uri Uri, string Content);

/// <summary>Bounded subscription downloader that always rejects loopback, private and link-local targets.</summary>
public sealed class ProxySubscriptionDownloader(
    IHttpClientFactory httpClientFactory,
    IProxySettingsReader settingsService,
    ILogger<ProxySubscriptionDownloader>? logger = null) : IProxySubscriptionDownloader
{
    internal ProxyExecutionCodeGate Execution { private get; init; } = ProxySubscriptionContentNormalizer.BundledGate;

    internal bool StrictDirectOnly { private get; init; }

    public Task<ProxySubscriptionDownloadOptionsDto> GetDownloadOptionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProxySubscriptionDownloadOptionsDto(ProxySubscriptionNetworkPolicy.HasSystemProxy()));

    public async Task<ProxySubscriptionDownload> DownloadAsync(string url, ProxySubscriptionDownloadRoute downloadRoute, CancellationToken cancellationToken,
        IProxySubscriptionNormalizer? normalizer = null)
    {
        if (StrictDirectOnly && downloadRoute != ProxySubscriptionDownloadRoute.Direct)
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        var allowInsecureSources = !StrictDirectOnly && (await settingsService.GetAsync(cancellationToken)).AllowInsecureSubscriptionSources;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (allowInsecureSources ? uri.Scheme is not ("http" or "https") : uri.Scheme != Uri.UriSchemeHttps) ||
            uri.UserInfo.Length != 0 || uri.IsLoopback)
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);

        IPAddress[] addresses;
        if (IPAddress.TryParse(uri.Host, out var literalAddress)) addresses = [literalAddress];
        else
        {
            try { addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken); }
            catch (SocketException) { throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionFetchFailed); }
        }
        if (addresses.Length == 0 || addresses.Any(ProxySubscriptionNetworkPolicy.IsPrivateAddress))
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);

        if (!Enum.IsDefined(downloadRoute)) throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        if (downloadRoute == ProxySubscriptionDownloadRoute.SystemProxy && !ProxySubscriptionNetworkPolicy.HasSystemProxy(uri))
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionSystemProxyUnavailable);

        logger?.LogInformation("Proxy subscription download started. Route={Route} SourceHostHash={SourceHostHash}",
            downloadRoute, HashForLog(uri.DnsSafeHost));

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        // Subscription services commonly select the returned format by User-Agent. Without a
        // Mihomo-compatible value they may return a generic Base64 node list or an HTML page
        // instead of the YAML configuration accepted by the Server's profile importer.
        request.Headers.UserAgent.ParseAdd("clash.meta");
        HttpResponseMessage response;
        var clientName = (downloadRoute, allowInsecureSources) switch
        {
            (ProxySubscriptionDownloadRoute.Direct, false) => "ProxySubscriptionDirect",
            (ProxySubscriptionDownloadRoute.Direct, true) => "ProxySubscriptionDirectInsecureTls",
            (ProxySubscriptionDownloadRoute.SystemProxy, false) => "ProxySubscriptionSystemProxy",
            _ => "ProxySubscriptionSystemProxyInsecureTls",
        };
        using var http = httpClientFactory.CreateClient(clientName);
        var transportFailure = downloadRoute == ProxySubscriptionDownloadRoute.SystemProxy
            ? ProxyProblemCodes.SubscriptionSystemProxyUnavailable
            : ProxyProblemCodes.SubscriptionFetchFailed;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (HttpRequestException) { throw new ProxySubscriptionException(transportFailure); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new ProxySubscriptionException(transportFailure); }
        using (response)
        {
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > ProxySubscriptionBody.MaximumBytes)
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionFetchFailed);
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var body = normalizer is null
                ? await Execution.ReadAsync(stream, cancellationToken)
                : await ProxySubscriptionContentNormalizer.ReadOwnedBodyAsync(normalizer, stream, cancellationToken);
            if (body.TooLarge) throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionFetchFailed);
            if (body.Content is not { } normalized) throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
            logger?.LogInformation("Proxy subscription download completed. Route={Route} SourceHostHash={SourceHostHash} Bytes={Bytes} NormalizedCharacters={NormalizedCharacters}",
                downloadRoute, HashForLog(uri.DnsSafeHost), body.Bytes, normalized.Length);
            return new ProxySubscriptionDownload(uri, normalized);
        }
        catch (HttpRequestException) { throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionFetchFailed); }
        catch (IOException) { throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionFetchFailed); }
        }
    }

    private static string HashForLog(string value)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

}

/// <summary>Owns subscription connections for one request or queued operation.</summary>
internal sealed class ProxySubscriptionHttpClientFactory : IHttpClientFactory, IDisposable
{
    private readonly Dictionary<string, SocketsHttpHandler> _handlers = new(StringComparer.Ordinal);
    private bool _disposed;

    public HttpClient CreateClient(string name)
    {
        lock (_handlers)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_handlers.TryGetValue(name, out var handler))
            {
                handler = CreateHandler(name);
                _handlers.Add(name, handler);
            }
            return new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        }
    }

    private static SocketsHttpHandler CreateHandler(string name)
    {
        var (useProxy, insecure) = name switch
        {
            "ProxySubscriptionDirect" => (false, false),
            "ProxySubscriptionDirectInsecureTls" => (false, true),
            "ProxySubscriptionSystemProxy" => (true, false),
            "ProxySubscriptionSystemProxyInsecureTls" => (true, true),
            _ => throw new ArgumentException("Unknown subscription HTTP client.", nameof(name)),
        };
        var systemProxy = useProxy ? HttpClient.DefaultProxy : null;
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy,
            Proxy = systemProxy,
            AllowAutoRedirect = false,
            ConnectCallback = systemProxy is null ? ProxySubscriptionNetworkPolicy.ConnectAsync
                : (context, ct) => ProxySubscriptionNetworkPolicy.ConnectUsingSystemProxyAsync(systemProxy, context, ct),
        };
        if (insecure)
            handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
        return handler;
    }

    public void Dispose()
    {
        lock (_handlers)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var handler in _handlers.Values) handler.Dispose();
            _handlers.Clear();
        }
    }
}

internal static class ProxySubscriptionNetworkPolicy
{
    public static bool HasSystemProxy() =>
        HasSystemProxy(new Uri("https://relaxkonos.invalid/")) || HasSystemProxy(new Uri("http://relaxkonos.invalid/"));

    public static bool HasSystemProxy(Uri destination)
        => TryGetSystemProxy(HttpClient.DefaultProxy, destination) is not null;

    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        => await ConnectCoreAsync(context.DnsEndPoint, cancellationToken, allowPrivateEndpoint: false);

    /// <summary>Allows only the exact endpoint selected by the Server's system proxy configuration.</summary>
    public static async ValueTask<Stream> ConnectUsingSystemProxyAsync(IWebProxy systemProxy, SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var destination = context.InitialRequestMessage.RequestUri;
        var proxy = destination is null ? null : TryGetSystemProxy(systemProxy, destination);
        var isConfiguredProxy = proxy is not null && EndpointMatches(context.DnsEndPoint, proxy);
        return await ConnectCoreAsync(context.DnsEndPoint, cancellationToken, allowPrivateEndpoint: isConfiguredProxy);
    }

    private static Uri? TryGetSystemProxy(IWebProxy? systemProxy, Uri destination)
    {
        try
        {
            if (systemProxy is null) return null;
            var proxy = systemProxy.GetProxy(destination);
            return proxy is not null && !Uri.Compare(proxy, destination, UriComponents.HttpRequestUrl,
                       UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase).Equals(0)
                ? proxy
                : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or UriFormatException) { return null; }
    }

    private static bool EndpointMatches(DnsEndPoint endpoint, Uri proxy) =>
        endpoint.Port == proxy.Port && string.Equals(endpoint.Host.TrimEnd('.'), proxy.DnsSafeHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<Stream> ConnectCoreAsync(DnsEndPoint endpoint, CancellationToken cancellationToken, bool allowPrivateEndpoint)
    {
        IPAddress[] addresses;
        try { addresses = await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken); }
        catch (SocketException exception) { throw new HttpRequestException("Subscription host could not be resolved.", exception); }
        var address = addresses.FirstOrDefault(candidate => allowPrivateEndpoint || !IsPrivateAddress(candidate));
        if (address is null) throw new HttpRequestException("Subscription host resolves to a prohibited network.");
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsPrivateAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return true;
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return address.GetAddressBytes()[0] is 0xfc or 0xfd;
        var bytes = address.GetAddressBytes();
        return bytes[0] is 0 or 10 or 127 ||
               (bytes[0] == 169 && bytes[1] == 254) ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168);
    }
}
