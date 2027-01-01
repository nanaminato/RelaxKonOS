using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Proxy;

/// <summary>A subscription URL can itself grant access. Back up only the intent and require a
/// new binding to the same HTTPS origin. No download, publication or controller call occurs here.</summary>
internal sealed class ProxySubscriptionRecovery(IProxySubscriptionRepository subscriptions, IProxyProfileRepository profiles)
{
    internal const string Domain = "mihomo.subscription";
    internal sealed record Intent(string Name, string ProfileName, string Host, int Port, ProxySubscriptionDownloadRoute Route);

    internal async Task<ProxySubscriptionBackup?> ExportAsync(Guid id, BusinessRecovery scope, CancellationToken ct)
    {
        var source = await subscriptions.GetAsync(id, ct);
        if (source is null) return null;
        var profile = await profiles.GetAsync(source.Subscription.ProfileId, ct);
        if (profile is null || profile.EngineId != Mihomo.MihomoEngine.Id ||
            !ValidName(source.Subscription.Name) || !ValidName(profile.Name))
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        var uri = Validate(source.Url);
        var intent = new Intent(source.Subscription.Name, profile.Name, uri.IdnHost, uri.Port, source.DownloadRoute);
        if (!ValidIntent(intent)) throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        var bytes = EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
            Domain, scope.HostId, scope.SubjectId, 0, scope.Key, intent));
        if (bytes.Length > ProxySubscriptionBackup.MaximumBytes)
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        return new(bytes);
    }

    internal async Task<ProxySubscriptionDto> RestoreAsync(RestoreProxySubscriptionRequest request,
        BusinessRecovery scope, Func<Task> requireCurrent, CancellationToken ct)
    {
        if (!request.Confirmed || request.Data is not { Length: > 0 and <= ProxySubscriptionBackup.MaximumBytes })
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        var uri = Validate(request.SourceUrl);
        StateRestoreResult<Intent> result;
        try
        {
            result = EncryptedBusinessStateVault.Restore<Intent>(EncryptedBusinessStateVault.Decode(request.Data),
                Domain, scope.HostId, scope.SubjectId, 0, scope.Key);
        }
        catch (JsonException) { throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid); }
        if (result.Outcome == StateRestoreOutcome.KeyUnavailable)
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionRecoveryUnavailable);
        if (result.Outcome != StateRestoreOutcome.Restored || result.Value is not { } intent ||
            uri.IdnHost != intent.Host || uri.Port != intent.Port || !ValidIntent(intent))
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        return await subscriptions.RestoreInactiveAsync(intent.Name, intent.ProfileName, uri.AbsoluteUri, intent.Route, requireCurrent, ct);
    }

    internal static bool ValidIntent(Intent intent) =>
        ValidName(intent.Name) && ValidName(intent.ProfileName) && Enum.IsDefined(intent.Route) &&
        intent.Host is { Length: > 0 and <= 253 } && intent.Port is > 0 and <= 65535 &&
        Uri.CheckHostName(intent.Host) == UriHostNameType.Dns &&
        Uri.TryCreate($"https://{intent.Host}:{intent.Port}/", UriKind.Absolute, out var origin) &&
        !origin.IsLoopback && origin.IdnHost == intent.Host;

    private static bool ValidName(string? name) => name is { Length: >= 1 and <= 128 } && name == name.Trim() &&
        !name.Any(char.IsControl) && !name.Contains("://", StringComparison.Ordinal);

    private static Uri Validate(string? url)
    {
        if (url is not { Length: >= 1 and <= 8192 } || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.IsLoopback || uri.Port <= 0 || uri.HostNameType != UriHostNameType.Dns ||
            IPAddress.TryParse(uri.IdnHost, out _))
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        return uri;
    }
}
