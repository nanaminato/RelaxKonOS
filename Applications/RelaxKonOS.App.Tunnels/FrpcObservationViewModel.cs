using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.App.Tunnels;

public sealed record FrpcInstanceRow(FrpcInstanceDto Item, string Title);

public sealed partial class FrpcObservationViewModel : TunnelObservableObject, IDisposable
{
    private readonly IServerFrpcObservation client;
    private readonly ISystemLanguage language;
    private readonly CancellationTokenSource lifetime = new();
    private FrpcWorkspace? workspace;
    private FrpcProxyView? details;
    private FrpcInstanceRow? instance;
    private FrpcDraftDto? draft;
    private FrpcPublishReviewDto? publishReview;
    private bool busy, disposed, confirming;
    private string? notice;

    public FrpcObservationViewModel(IServerFrpcObservation client, ISystemLanguage language)
        : base(key => TunnelsLocalization.Resolve(language, key, key))
    {
        this.client = client;
        this.language = language;
        language.LanguageChanged += LanguageChanged;
    }

    private string Text(string key, params object[] args) => Format("tunnels.native." + key, args);
    public IReadOnlyList<FrpcInstanceRow> Instances { get; private set; } = [];
    public IReadOnlyList<FrpcDraftDto> Drafts => workspace?.Drafts ?? [];
    public IReadOnlyList<FrpcProxyDto> Proxies => details?.Proxies ?? [];
    public bool Ready => !disposed && !busy;
    public bool CanSelect => Ready && !confirming;
    public bool Confirming => confirming;
    public bool HasSelection => instance != null;
    public bool HasDetails => details != null;
    public bool CanInspect => CanSelect && instance is { Item.ConfigurationGap: false };
    public bool CanBind => Ready && workspace != null && details != null && instance != null && draft != null &&
        client.CanBind(workspace, instance.Item, draft);
    public bool CanUnbind => Ready && workspace != null && instance != null && client.CanUnbind(workspace, instance.Item);
    public bool CanPublish => Ready && workspace != null && details != null && instance != null && draft != null &&
        client.CanPublish(workspace, instance.Item, draft);
    public bool CanConfirm => confirming && (publishReview != null || CanBind || CanUnbind);
    public string Notice => busy ? Localize("tunnels.status.loading") : notice == null ? "" : Text(notice);
    public string Coverage => workspace?.Instances?.Summary.Outcome switch
    {
        ObservationOutcome.Complete => Instances.Count == 0 ? Text("empty") : Text("count", Instances.Count),
        ObservationOutcome.Partial => Text("partial", Instances.Count),
        _ => workspace == null ? "" : Text("unknown")
    };
    public string DraftStatus => workspace == null ? "" : workspace.Drafts == null ? Text("draftFailure") :
        Drafts.Count == 0 ? Text("noDraft") : Text("draftCount", Drafts.Count);
    public string Lifetime => instance == null ? "" : Text(instance.Item.Origin == FrpcInstanceOrigin.ServerChild ? "child" : "service");
    public string Binding => instance == null ? "" : instance.Item.Binding is not { } link ? Text("unbound") :
        Text("linked", Drafts.FirstOrDefault(d => d.Id == link.ProfileId)?.Name ?? Text("missing"), link.ProfileRevision);
    public string Evidence => instance == null ? "" : instance.Item.ConfigurationGap ? Text("gap") :
        details == null ? Text("inspectHint") : Text("details", details.ServerPort, Proxies.Count,
            Text(details.TokenDeclared ? "declared" : "undeclared"));
    public string Confirmation => !confirming || instance == null ? "" :
        publishReview is { } review ? Text("publishQuestion", draft?.Name ?? Text("missing"), review.ProfileRevision,
            instance.Title, review.PreviousCount, review.DesiredCount) :
        instance.Item.Binding != null ? Text("unlinkQuestion", instance.Title, Binding) :
        Text("linkQuestion", instance.Title, draft!.Name, draft.Revision);

    public FrpcInstanceRow? Instance
    {
        get => instance;
        set
        {
            if (!CanSelect || ReferenceEquals(value, instance) || value != null && !Instances.Any(x => ReferenceEquals(x, value))) return;
            instance = value;
            details = null;
            draft = null;
            Publish();
        }
    }

    public FrpcDraftDto? Draft
    {
        get => draft;
        set
        {
            if (!CanSelect || ReferenceEquals(value, draft) || value != null && !Drafts.Any(x => ReferenceEquals(x, value))) return;
            draft = value;
            Publish();
        }
    }

    private void Clear()
    {
        workspace = null;
        instance = null;
        draft = null;
        details = null;
        publishReview = null;
        confirming = false;
        Instances = [];
    }

    private static bool ExpectedFailure(Exception error) => error is OperationCanceledException or UnauthorizedAccessException or
        InvalidOperationException or HttpRequestException or IOException or System.Text.Json.JsonException or TimeoutException;

    private void Publish() => OnPropertyChanged(string.Empty);

    private void Rebuild()
    {
        Instances = workspace?.Instances?.Items.Select((item, index) => new FrpcInstanceRow(item,
            Text("row", index + 1, Text(item.Origin.ToString()), item.InstanceRef[..8]))).ToArray() ?? [];
        instance = Instances.FirstOrDefault(row => ReferenceEquals(row.Item, instance?.Item));
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!Ready) return;
        Clear();
        busy = true;
        notice = null;
        Publish();
        try
        {
            var next = await client.ObserveAsync(lifetime.Token);
            if (disposed) return;
            if (!client.IsCurrent(next)) throw new InvalidOperationException();
            workspace = next;
            Rebuild();
        }
        catch (Exception e) when (ExpectedFailure(e)) { Clear(); notice = "reload"; }
        finally { busy = false; Publish(); }
    }

    [RelayCommand]
    private async Task InspectAsync()
    {
        if (!CanInspect || workspace == null || instance == null) return;
        var snapshot = workspace;
        var selected = instance.Item;
        busy = true;
        details = null;
        Publish();
        try
        {
            var value = await client.DetailsAsync(snapshot, selected, lifetime.Token);
            if (disposed || workspace != snapshot || !client.IsCurrent(snapshot) ||
                value.InstanceRef != selected.InstanceRef || value.Revision != selected.Revision)
                throw new InvalidOperationException();
            details = value;
        }
        catch (Exception e) when (ExpectedFailure(e)) { Clear(); notice = "reload"; }
        finally { busy = false; Publish(); }
    }

    [RelayCommand]
    private async Task PreviewPublishAsync()
    {
        if (!CanSelect || !CanPublish || workspace == null || instance == null || draft == null) return;
        var snapshot = workspace;
        var target = instance.Item;
        var profile = draft;
        busy = true;
        publishReview = null;
        confirming = false;
        Publish();
        try
        {
            var review = await client.PreviewPublishAsync(snapshot, target, profile, lifetime.Token);
            if (disposed || workspace != snapshot || !client.IsCurrent(snapshot))
                throw new InvalidOperationException();
            publishReview = review;
            confirming = true;
        }
        catch (Exception e) when (ExpectedFailure(e)) { Clear(); notice = "reload"; }
        finally { busy = false; Publish(); }
    }

    [RelayCommand]
    private void Review()
    {
        if (!CanSelect || !(CanBind || CanUnbind)) return;
        publishReview = null;
        confirming = true;
        Publish();
    }

    [RelayCommand]
    private void Cancel()
    {
        publishReview = null;
        confirming = false;
        Publish();
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (!CanConfirm || workspace == null || instance == null) return;
        var snapshot = workspace;
        var target = instance.Item;
        var profile = draft;
        var review = publishReview;
        Clear();
        busy = true;
        Publish();
        try
        {
            if (review != null)
            {
                var receipt = await client.ApplyPublishAsync(snapshot, review, lifetime.Token);
                notice = receipt.Outcome switch
                {
                    FrpcPublishOutcomeKind.Verified => "published",
                    FrpcPublishOutcomeKind.Compensated => "publishRestored",
                    FrpcPublishOutcomeKind.Reconcile => "publishReconcile",
                    _ => "reload"
                };
            }
            else if (target.Binding == null)
            {
                await client.BindAsync(snapshot, target, profile!, lifetime.Token);
                notice = "changed";
            }
            else
            {
                await client.UnbindAsync(snapshot, target, lifetime.Token);
                notice = "changed";
            }
        }
        catch (Exception e) when (ExpectedFailure(e)) { notice = "verify"; }
        finally { busy = false; Publish(); }
    }

    public void CheckScope()
    {
        if (workspace == null || client.IsCurrent(workspace)) return;
        Clear();
        notice = "reload";
        Publish();
    }

    private void LanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        CheckScope();
        Rebuild();
        Publish();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        language.LanguageChanged -= LanguageChanged;
        Clear();
        lifetime.Cancel();
        lifetime.Dispose();
        Publish();
    }
}
