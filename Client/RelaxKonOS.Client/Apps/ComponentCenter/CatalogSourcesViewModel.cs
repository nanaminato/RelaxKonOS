using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public sealed record CatalogSourceRow(ComponentCatalogSourceView View) : ICatalogSourceRow
{
    string ICatalogSourceRow.Status => Status.Resolve();
    string ICatalogSourceRow.Trust => Trust.Resolve();

    public string Id => View.Policy.SourceId;
    public string Name => View.Policy.DisplayName;
    public string Publisher => View.Policy.PublisherId;
    public string Origin => View.Policy.BaseUri;
    public string Fingerprints => string.Join("\n", View.Policy.KeyFingerprints);
    public string Providers => string.Join(", ", View.Policy.InstallerProviders);
    public string Sequence => View.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public LocalizedStatus Status => LocalizedStatus.Key("component_center.sources.status." + View.Status);
    public LocalizedStatus Trust => LocalizedStatus.Key("component_center.sources.trust." + View.Policy.Trust);
    public string Problem => View.ProblemCode ?? "";
}

/// <summary>Device-local source approval. This never changes a server's runtime/Helper trust policy.</summary>
public sealed partial class CatalogSourcesViewModel : ObservableObject, IDisposable, ICatalogSourcesViewModel
{
    public Func<string, string> Labels => key => LocalizedText.Get(key, $"[missing: {key}]");
    public RelaxKonOS.AppSDK.ISystemLanguage Language => App.Services.GetRequiredService<Services.LocalizationService>();

    IEnumerable<ICatalogSourceRow> ICatalogSourcesViewModel.Sources => Sources;
    string ICatalogSourcesViewModel.ReviewTrust => ReviewTrust.Resolve();
    string ICatalogSourcesViewModel.Notice => Notice.Resolve();
    ICommand ICatalogSourcesViewModel.RefreshCommand => RefreshCommand;
    ICommand ICatalogSourcesViewModel.EditCommand => EditCommand;
    ICommand ICatalogSourcesViewModel.DisableCommand => DisableCommand;
    ICommand ICatalogSourcesViewModel.RemoveCommand => RemoveCommand;
    ICommand ICatalogSourcesViewModel.ReviewCommand => ReviewCommand;
    ICommand ICatalogSourcesViewModel.ConfirmCommand => ConfirmCommand;
    ICommand ICatalogSourcesViewModel.CancelReviewCommand => CancelReviewCommand;

    private readonly ComponentCatalogSourceStore _store;
    private ComponentCatalogSourcePolicy? _review;
    private long _expectedRevision;
    public ObservableCollection<CatalogSourceRow> Sources { get; } = [];
    public IComponentCatalogSourceDraft Draft { get; }
    [ObservableProperty] private bool _isReviewing;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private LocalizedStatus _notice = LocalizedStatus.Literal("");
    public string ReviewIdentity => _review is null ? "" : _review.DisplayName + " · " + _review.SourceId + " · " + _review.PublisherId;
    public string ReviewOrigin => _review is null ? "" : _review.BaseUri + _review.CatalogPath;
    public string ReviewKeys => _review is null ? "" : string.Join("\n", _review.KeyFingerprints);
    public string ReviewProviders => _review is null ? "" : string.Join(", ", _review.InstallerProviders);
    public string ReviewNetworks => _review is null ? "" : string.Join(", ", _review.PrivateNetworks.Select(grant => grant.Cidr + ":" + grant.Port));
    public string ReviewFingerprint => _review?.Fingerprint ?? "";
    public string ReviewValidity => _review is null ? "" : _review.MaximumValiditySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " s";
    public LocalizedStatus ReviewTrust => LocalizedStatus.Key("component_center.sources.trust." + (_review?.Trust ?? "user-trusted"));
    public bool CanConfirm => _store.RecoveryProblem is null && IsReviewing && _review is not null && !IsBusy;
    public bool CanEdit => _store.RecoveryProblem is null && !IsBusy && !IsReviewing;

    public CatalogSourcesViewModel(ComponentCatalogSourceStore store, IComponentCatalogSourceDraft draft)
    {
        _store = store;
        Draft = draft;
        _store.Changed += Changed;
        Draft.PropertyChanged += DraftChanged;
        Reload();
    }

    private void Changed(object? sender, EventArgs args) => Avalonia.Threading.Dispatcher.UIThread.Post(Reload);
    public void Reload()
    {
        try { Sources.Clear(); foreach (var view in _store.Sources()) Sources.Add(new CatalogSourceRow(view)); }
        catch (Exception error) when (Known(error)) { Notice = LocalizedStatus.Key("component_center.sources.state_failed"); }
    }
    private static bool Known(Exception error) => error is RuntimePolicyException or IOException or UnauthorizedAccessException or InvalidDataException
        or InvalidOperationException or ArgumentException or System.Text.Json.JsonException;

    private void DraftChanged(object? sender, PropertyChangedEventArgs args) => ClearReview();
    private void ReviewChanged()
    {
        foreach (var name in new[] { nameof(ReviewIdentity), nameof(ReviewOrigin), nameof(ReviewKeys), nameof(ReviewProviders), nameof(ReviewNetworks),
            nameof(ReviewFingerprint), nameof(ReviewValidity), nameof(ReviewTrust), nameof(CanConfirm), nameof(CanEdit) }) OnPropertyChanged(name);
        ConfirmCommand.NotifyCanExecuteChanged();
    }
    private void ClearReview() { _review = null; IsReviewing = false; ReviewChanged(); }
    partial void OnIsBusyChanged(bool value) => ReviewChanged();

    [RelayCommand]
    private void Review()
    {
        if (IsBusy || _store.RecoveryProblem is not null) return;
        try
        {
            var providers = new List<string>();
            if (Draft.AllowRoapp) providers.Add("roapp"); if (Draft.AllowApt) providers.Add("apt");
            if (Draft.AllowArchive) providers.Add("archive"); if (Draft.AllowDownload) providers.Add("download");
            var trust = Draft.SourceId.Trim() == "relaxkonos-official-components" && Draft.PublisherId.Trim() == "relaxkon"
                && Draft.KeyId.Trim() == OfficialRuntimeCatalog.KeyId && Draft.PublicKeySpki.Trim() == OfficialRuntimeCatalog.PublicKeySpki ? "official" : "user-trusted";
            _review = new ComponentCatalogSourcePolicy(1, Draft.SourceId.Trim(), Draft.DisplayName.Trim(), Draft.PublisherId.Trim(), trust,
                new Uri(Draft.BaseUri.Trim(), UriKind.Absolute).AbsoluteUri, Draft.CatalogPath.Trim(),
                new Dictionary<string, string>(StringComparer.Ordinal) { [Draft.KeyId.Trim()] = Draft.PublicKeySpki.Trim() }, providers.ToArray(),
                string.IsNullOrWhiteSpace(Draft.PrivateNetwork) ? [] : [new RuntimePrivateNetwork(Draft.PrivateNetwork.Trim(), int.Parse(Draft.PrivatePort, System.Globalization.CultureInfo.InvariantCulture))],
                int.Parse(Draft.MaximumValiditySeconds, System.Globalization.CultureInfo.InvariantCulture), true);
            _review.Validate(); _expectedRevision = _store.Revision;
            IsReviewing = true; Notice = LocalizedStatus.Key("component_center.sources.review_notice"); ReviewChanged();
        }
        catch (Exception error) when (Known(error) || error is FormatException or OverflowException)
        { ClearReview(); Notice = LocalizedStatus.Key("component_center.sources.invalid"); }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (!CanConfirm || _review is not { } policy) return;
        try { _store.Approve(policy, _expectedRevision, policy.Fingerprint); ClearReview(); Notice = LocalizedStatus.Key("component_center.sources.approved"); }
        catch (Exception error) when (Known(error)) { Notice = LocalizedStatus.Key("component_center.sources.approval_failed"); }
    }
    [RelayCommand] private void CancelReview() => ClearReview();
    [RelayCommand]
    private void Edit(CatalogSourceRow? row)
    {
        if (row is null || IsBusy) return;
        var policy = row.View.Policy;
        Draft.SourceId = policy.SourceId; Draft.DisplayName = policy.DisplayName; Draft.PublisherId = policy.PublisherId;
        Draft.BaseUri = policy.BaseUri; Draft.CatalogPath = policy.CatalogPath;
        Draft.MaximumValiditySeconds = policy.MaximumValiditySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Draft.KeyId = policy.PublicKeysSpki.Keys.First(); Draft.PublicKeySpki = policy.PublicKeysSpki[Draft.KeyId];
        Draft.AllowRoapp = policy.InstallerProviders.Contains("roapp"); Draft.AllowApt = policy.InstallerProviders.Contains("apt");
        Draft.AllowArchive = policy.InstallerProviders.Contains("archive"); Draft.AllowDownload = policy.InstallerProviders.Contains("download");
        Draft.PrivateNetwork = policy.PrivateNetworks.FirstOrDefault()?.Cidr ?? "";
        Draft.PrivatePort = (policy.PrivateNetworks.FirstOrDefault()?.Port ?? 443).ToString(System.Globalization.CultureInfo.InvariantCulture);
        // The UI edits one key/network at a time. Additional deployment-provisioned entries cannot be silently discarded.
        if (policy.PublicKeysSpki.Count != 1 || policy.PrivateNetworks.Length > 1)
        { ClearReview(); Notice = LocalizedStatus.Key("component_center.sources.complex_policy"); return; }
        Review();
    }
    [RelayCommand]
    private void Disable(CatalogSourceRow? row)
    {
        if (row is null || IsBusy) return;
        try { _store.SetEnabled(row.Id, false, _store.Revision); Notice = LocalizedStatus.Key("component_center.sources.disabled"); }
        catch (Exception error) when (Known(error)) { Notice = LocalizedStatus.Key("component_center.sources.approval_failed"); }
    }
    [RelayCommand]
    private void Remove(CatalogSourceRow? row)
    {
        if (row is null || IsBusy) return;
        try { _store.Remove(row.Id, _store.Revision); Notice = LocalizedStatus.Key("component_center.sources.removed"); }
        catch (Exception error) when (Known(error)) { Notice = LocalizedStatus.Key("component_center.sources.approval_failed"); }
    }
    [RelayCommand]
    private async Task RefreshAsync(CatalogSourceRow? row)
    {
        if (row is null || IsBusy) return;
        IsBusy = true;
        try { await _store.RefreshAsync(row.Id); Notice = LocalizedStatus.Key("component_center.sources.refreshed"); }
        catch (Exception error) when (Known(error) || error is HttpRequestException or OperationCanceledException)
        { Notice = LocalizedStatus.Key("component_center.sources.refresh_failed"); }
        finally { IsBusy = false; Reload(); }
    }
    public void Dispose()
    {
        Draft.PropertyChanged -= DraftChanged;
        _store.Changed -= Changed;
    }
}
