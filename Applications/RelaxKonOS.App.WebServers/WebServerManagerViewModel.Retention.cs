using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.App.WebServers;

public sealed partial class WebServerManagerViewModel
{
    public Func<NginxRetainedAuthorization, Func<bool>, Task>? ShowRetentionGrantAsync { get; set; }

    [ObservableProperty] private IReadOnlyList<NginxRetainedInventory> _retainedTrees = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RetentionDescription))]
    private NginxRetainedInventory? _retainedTree;
    [ObservableProperty] private string _retentionNotice = "";
    [ObservableProperty] private string _retentionPlan = "";

    public bool ShowRetention => (IsWindowsServer || IsLinuxServer) && _windowConnection.IsController && HasManagePermission;
    public string RetentionDescription => RetainedTree is { } item ? Describe(item) : "";

    private string Local(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Text("webservers.retained." + key), args);

    private string Describe(NginxRetainedInventory item)
    {
        var detail = Local("summary", item.Id, item.Files, item.Directories, item.Bytes, item.Revision);
        return item.Recovery is { } recovery
            ? detail + "\n" + Local(recovery.ReceiptCommitted ? "cleanup" : "recover", recovery.OriginalPlanId)
            : detail;
    }

    private static bool Digest(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigitUpper);
    private static bool ValidTree(NginxRetainedInventory item) => item is { Files: > 0 and <= 4096, Directories: >= 0,
        Bytes: > 0 and <= 268435456 } && item.Directories <= 4096 - item.Files && item.Id != Guid.Empty &&
        Digest(item.Revision) && (item.Recovery == null || BrowserApiRoutes.IsRemovalPlanId(item.Recovery.OriginalPlanId)
            && Digest(item.Recovery.Digest));

    [RelayCommand]
    private async Task LoadRetainedAsync()
    {
        if (!ShowRetention || !CanRefresh) return;
        IsLoading = true;
        RetentionNotice = "";
        RetainedTree = null;
        RetainedTrees = [];
        try
        {
            var rows = await _client.ListRetainedNginxAsync();
            if (!ShowRetention) return;
            if (rows.Count > 128 || rows.Any(i => !ValidTree(i)) || rows.Select(i => i.Id).Distinct().Count() != rows.Count)
                throw new InvalidDataException();
            RetainedTrees = rows;
            RetentionNotice = Local(rows.Count == 0 ? "empty" : "choose");
        }
        catch { RetentionNotice = Local("unavailable"); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task HandoffRetentionAsync()
    {
        if (!ShowRetention || !CanRefresh || RetainedTree is not { } item || !ValidTree(item) ||
            ConfirmServiceActionAsync is not { } confirm || ShowRetentionGrantAsync is not { } display) return;
        bool Current() => ShowRetention && ReferenceEquals(item, RetainedTree) && RetainedTrees.Any(t => ReferenceEquals(t, item));
        if (!Current()) return;
        IsLoading = true;
        RetentionNotice = Local("unavailable");
        NginxRetainedAuthorization? grant = null;
        try
        {
            var review = await _client.ReviewRetainedNginxAsync(item.Id);
            if (!Current() || review.Target != item || !Digest(review.Proof) || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId))
                return;
            var expiry = DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds);
            if (expiry <= DateTimeOffset.UtcNow || expiry > DateTimeOffset.UtcNow.AddSeconds(305)) return;
            var receipt = item.Recovery?.OriginalPlanId ?? review.PlanId;
            if (!await confirm(Local("issue"), Local("confirm", Describe(item), review.PlanId, receipt)))
            {
                RetentionNotice = "";
                return;
            }
            if (!Current() || expiry <= DateTimeOffset.UtcNow) return;
            RetentionPlan = receipt;
            RetentionNotice = Local("uncertain");
            var issued = await _client.AuthorizeRetainedNginxAsync(item.Id, new(review, true));
            if (!WebServerApiRoutes.IsRetainedAuthorization(issued.AuthorizationId) ||
                !issued.AuthorizationId.StartsWith($"ngx-{item.Id:N}-", StringComparison.Ordinal) ||
                issued.Id != item.Id || issued.PlanId != review.PlanId) return;
            grant = issued;
            if (Current() && issued.ExpiresAt <= expiry && issued.ExpiresAt > DateTimeOffset.UtcNow)
                await display(issued, Current);
        }
        catch { /* Keep authorization responses and transport details out of UI messages. */ }
        finally
        {
            if (grant != null && _windowConnection.IsCurrent)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try
                {
                    if (await _client.RevokeRetainedNginxAsync(new(grant.AuthorizationId), timeout.Token))
                        RetentionNotice = Local("revoked");
                }
                catch { RetentionNotice = Local("uncertain"); }
            }
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task CheckRetentionReceiptAsync()
    {
        if (!ShowRetention || !CanRefresh) return;
        var plan = RetentionPlan.Trim();
        RetentionNotice = Local("missing");
        if (!BrowserApiRoutes.IsRemovalPlanId(plan)) return;
        IsLoading = true;
        try
        {
            var result = await _client.GetRetainedNginxReceiptAsync(plan);
            if (ShowRetention && RetentionPlan.Trim() == plan && result?.PlanId == plan &&
                result.Id != Guid.Empty && Digest(result.Revision))
                RetentionNotice = Local("done", result.Id, result.Revision);
        }
        catch { RetentionNotice = Local("unavailable"); }
        finally { IsLoading = false; }
    }
}
