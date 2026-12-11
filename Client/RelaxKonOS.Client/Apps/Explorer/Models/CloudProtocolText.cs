using RelaxKonOS.Client.Localization;

namespace RelaxKonOS.Client.Apps.Explorer.Models;

/// <summary>
/// The provider a connection speaks to. Every surface that names a cloud connection reads the
/// type through this one place, so the account rail, the overview card and the connection form
/// cannot disagree about what "baidu-netdisk" is called in the current language.
/// </summary>
public static class CloudProtocolText
{
    /// <summary>The protocol identifiers the server's cloud-storage module accepts.</summary>
    public const string WebDav = "webdav";
    public const string S3 = "s3";
    public const string BaiduNetdisk = "baidu-netdisk";

    public static string Name(string? protocol) => protocol?.Trim().ToLowerInvariant() switch
    {
        WebDav => LocalizedText.Get("explorer.cloud.protocol_webdav"),
        S3 => LocalizedText.Get("explorer.cloud.protocol_s3"),
        BaiduNetdisk => LocalizedText.Get("explorer.cloud.protocol_baidu"),
        { Length: > 0 } other => other,
        _ => LocalizedText.Get("explorer.cloud.protocol_unknown"),
    };

    /// <summary>
    /// Which form the connection editor shows. Unknown protocols fall back to the generic
    /// endpoint form instead of silently becoming a different provider.
    /// </summary>
    public static int FormIndex(string? protocol) => protocol?.Trim().ToLowerInvariant() switch
    {
        S3 => 1,
        BaiduNetdisk => 2,
        _ => 0,
    };

    /// <summary>OAuth providers authorize instead of accepting a stored password.</summary>
    public static bool UsesAuthorization(string? protocol) => FormIndex(protocol) >= 2;
}
