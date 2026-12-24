using System.Net;
using System.Text.RegularExpressions;

namespace RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxFieldValidation
{
    internal static bool IsSymbolicLink(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path) ? File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) : false; }
        catch (IOException) { return true; }
    }

    /// <summary>Allows a normal DNS name, the explicit local-development name <c>localhost</c>,
    /// or a literal IP address for LAN and pre-DNS use.
    /// The value is later emitted into Nginx's server_name directive, so never accept an
    /// arbitrary host string here.</summary>
    internal static bool IsValidServerName(string value) => value.Length <= 253 &&
        (value.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(value, out _)
            || Uri.CheckHostName(value) == UriHostNameType.Dns && DomainPattern().IsMatch(value));

    internal static bool TryNormalizeRootPath(string? supplied, out string? root, bool requireAccessibleDirectory)
    {
        root = null;
        if (string.IsNullOrWhiteSpace(supplied)) return true;
        try
        {
            if (!Path.IsPathFullyQualified(supplied.Trim())) return false;
            var fullPath = Path.GetFullPath(supplied.Trim());
            // The privileged ACL operation validates existence and symlinks before granting access.
            // A restricted parent may hide an otherwise valid directory from the Server until then.
            if ((requireAccessibleDirectory && (!Directory.Exists(fullPath) || IsSymbolicLink(fullPath))) || fullPath.Any(char.IsControl)
                || fullPath.IndexOfAny([' ', '\t', '"', '\'', ';', '#', '{', '}', '$']) >= 0) return false;
            root = fullPath;
            return true;
        }
        catch (Exception) when (supplied is not null) { return false; }
    }

    internal static bool TryNormalizeUpstream(string? supplied, out string upstream)
    {
        upstream = string.Empty;
        if (!Uri.TryCreate(supplied?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)) return false;
        upstream = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped).TrimEnd('/');
        return true;
    }

    internal static bool IsValidRoutePath(string value) => RoutePathPattern().IsMatch(value);

    [GeneratedRegex("^/(?:[A-Za-z0-9._~-]+/)*$", RegexOptions.CultureInvariant)]
    private static partial Regex RoutePathPattern();
    [GeneratedRegex("^(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z]{2,63}$", RegexOptions.CultureInvariant)]
    internal static partial Regex DomainPattern();
}
