using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Browser;

/// <summary>浏览器书签/历史记录 REST 端点路由常量。路径已含 /api/v1.0 前缀。Server 注册路由与 Client 拼接 URL 共用。
/// 所有端点需 JWT（[Authorize]），按 JWT sub claim 限定到当前用户。错误统一返回 RFC 7807 ProblemDetails。</summary>
public static class BrowserApiRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;

    /// <summary>Read or persist browser preferences for the authenticated user's workspace.</summary>
    public const string Settings = $"/{V1}/browser/settings";

    // ── bookmarks ──

    /// <summary>列举当前用户书签（GET，需 JWT）。query: offset（默认 0）、limit（默认 100，上限 500）。</summary>
    public const string Bookmarks = $"/{V1}/browser/bookmarks";
    public const string BookmarkLookup = $"{Bookmarks}/lookup";
    public const string Backup = $"{Bookmarks}/backup";
    public const string Restore = $"{Bookmarks}/restore";

    /// <summary>新增书签（POST，需 JWT）。body: CreateBookmarkRequest。同 URL 重复则更新 Title。</summary>
    public const string BookmarksCreate = $"/{V1}/browser/bookmarks";

    /// <summary>删除单个书签（DELETE，需 JWT）。route: id。仅当书签属于当前用户才删除。</summary>
    public const string BookmarksDelete = $"/{V1}/browser/bookmarks/{{id}}";

    public const string RemovalReview = $"{Bookmarks}/removal/review";
    public const string RemovalApply = $"{Bookmarks}/removal/apply";

    public const string UninstallReview = $"{Bookmarks}/uninstall/review";
    public const string UninstallAuthorize = $"{Bookmarks}/uninstall/authorize";
    public const string UninstallRevoke = $"{Bookmarks}/uninstall/revoke";

    public const string RemovalReceipt = $"{Bookmarks}/removal/receipts/{{planId}}";

    public static bool IsUninstallAuthorizationId(string? value) =>
        value is { Length: 68 } && value.StartsWith("bkm-", StringComparison.Ordinal) &&
        value[4..].All(char.IsAsciiHexDigitLower);

    public static bool IsRemovalPlanId(string? value) =>
        value is { Length: 38 } && value.StartsWith("uplan-", StringComparison.Ordinal) &&
        Guid.TryParseExact(value.AsSpan(6), "N", out var id) && id != Guid.Empty && value == $"uplan-{id:N}";

    // ── history ──

    /// <summary>列举当前用户历史记录（GET，需 JWT）。query: offset（默认 0）、limit（默认 100，上限 500，零/负数归一为 1）。</summary>
    public const string History = $"/{V1}/browser/history";

    /// <summary>记录一次访问（POST，需 JWT）。body: CreateHistoryEntryRequest。同 URL 累加 VisitCount。</summary>
    public const string HistoryCreate = $"/{V1}/browser/history";

    /// <summary>删除单条历史记录（DELETE，需 JWT）。route: id。仅当属于当前用户才删除。</summary>
    public const string HistoryDelete = $"/{V1}/browser/history/{{id}}";

    public const string HistoryUninstallReview = $"{History}/uninstall/review";
    public const string HistoryUninstallAuthorize = $"{History}/uninstall/authorize";
    public const string HistoryUninstallRevoke = $"{History}/uninstall/revoke";

    public static bool IsHistoryUninstallAuthorizationId(string? value) =>
        value is { Length: 68 } && value.StartsWith("hst-", StringComparison.Ordinal) &&
        value[4..].All(char.IsAsciiHexDigitLower);

    public const string HistoryRemovalReview = $"{History}/removal/review";
    public const string HistoryRemovalApply = $"{History}/removal/apply";
    public const string HistoryRemovalReceipt = $"{History}/removal/receipts/{{planId}}";
}

public sealed record BrowserBackup(byte[] Data)
{
    public const int MaximumBytes = 4 * 1024 * 1024;
    public const int MaximumBookmarks = 10000;
}

public sealed record BrowserRestoreResult(int Added, int Preserved);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BookmarkRemovalReview(string PlanId, string DataId, int Count, DateTimeOffset ExpiresAt, string Proof)
{
    public const string Target = "browser.bookmarks";
    public override string ToString() => $"Bookmark removal plan {PlanId} ({Count} records)";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BookmarkRemovalRequest(BookmarkRemovalReview Review, string ConfirmedDataId);

public interface IBrowserUninstallAuthorization
{
    string PlanId { get; }
    string AuthorizationId { get; }
    int Count { get; }
    DateTimeOffset ExpiresAt { get; }
}

/// <summary>A short-lived selection for the local installer. This is not a removal receipt.</summary>
public sealed record BookmarkUninstallAuthorization(string PlanId, string AuthorizationId, int Count, DateTimeOffset ExpiresAt)
    : IBrowserUninstallAuthorization
{
    public override string ToString() => $"{PlanId} ({Count})";
}

public sealed record BookmarkRemovalReceipt(string PlanId, string DataId, int Removed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HistoryRemovalReview(string PlanId, string DataId, int Count, DateTimeOffset ExpiresAt, string Proof)
{
    public const string Target = "browser.history";
    public override string ToString() => $"History removal plan {PlanId} ({Count} records)";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HistoryRemovalRequest(HistoryRemovalReview Review, string ConfirmedDataId);

public sealed record HistoryRemovalReceipt(string PlanId, string DataId, int Removed);

/// <summary>A short-lived selection for the local installer. This is not a removal receipt.</summary>
public sealed record HistoryUninstallAuthorization(string PlanId, string AuthorizationId, int Count, DateTimeOffset ExpiresAt)
    : IBrowserUninstallAuthorization
{
    public override string ToString() => $"{PlanId} ({Count})";
}
