namespace RelaxKonOS.Protocol.Browser;

/// <summary>Addresses eligible for workspace storage and exact bookmark lookup.</summary>
public static class BrowserAddress
{
    public static bool CanSync(string? url) =>
        url is { Length: > 0 and <= 8192 } && !url.Any(char.IsControl) && !url.Contains('\\') &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length != 0 && uri.UserInfo.Length == 0 &&
        uri.IsWellFormedOriginalString();
}
