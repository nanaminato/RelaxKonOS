using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Collections;
using Avalonia.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Certificates;

namespace RelaxKonOS.App.Certificates;

/// <summary>
/// Window-local certificate manager state. Long-running operations are tracked by id and polled
/// to a terminal state; private keys and ACME account material never leave the server.
/// </summary>
public sealed partial class CertificateManagerViewModel : ObservableObject
{
    private readonly IServerCertificates _client;
    public Func<string, string, string, Task<bool>>? ConfirmCertificateActionAsync { get; set; }
    private readonly ISystemLanguage _language;
    private readonly IAppPermissionScope _permissions;
    [ObservableProperty] private bool _isOperationLogExpanded;
    [ObservableProperty] private string _operationLog = string.Empty;
    partial void OnOperationTextChanged(CertificateStatusText value)
    {
        var text = value.Resolve();
        if (string.IsNullOrWhiteSpace(text) || text == _lastOperationLogText) return;
        _lastOperationLogText = text;
        OperationLog = string.Join(Environment.NewLine,
            OperationLog.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Append($"[{DateTime.Now:HH:mm:ss}] {text}").TakeLast(200));
    }
    private string _lastOperationLogText = string.Empty;
    private CancellationTokenSource? _operationCts;
    private readonly Func<bool> _isConnectionCurrent;
    private CertificateOperationDto? _activeOperation;
    private bool _cancelRequested;

    public CertificateManagerViewModel(IServerCertificates client, IAppPermissionScope permissions, ISystemLanguage language, Func<bool> isConnectionCurrent)
    {
        // Filtered DataGridCollectionView can apply a removal at the unfiltered source index.
        // Enumerate the current rows on refresh instead of forwarding positional changes.
        VisibleCertificates = new DataGridCollectionView(Certificates.Select(static row => row));
        Certificates.CollectionChanged += (_, _) =>
        {
            _selectionRevision++;
            if (!_replacingList) RefreshRows();
        };
        _client = client;
        _language = language;
        _statusText = Status("certificates.status.loading");
        WeakEventHandlerManager.Subscribe<ISystemLanguage, SystemLanguageChangedEventArgs, CertificateManagerViewModel>(
            language, nameof(ISystemLanguage.LanguageChanged), OnLanguageChanged);
        _permissions = permissions;
        _isConnectionCurrent = isConnectionCurrent;
        ChallengeTypes =
        [
            Option(CertificateChallengeType.DirectHttp01, "certificates.challenge.direct_http01"),
            Option(CertificateChallengeType.WebRootHttp01, "certificates.challenge.webroot_http01"),
            Option(CertificateChallengeType.Dns01, "certificates.challenge.dns01"),
        ];
        KeyAlgorithms =
        [
            Option(CertificateKeyAlgorithm.EcdsaP256, "certificates.key.ecdsa_p256"),
            Option(CertificateKeyAlgorithm.Rsa2048, "certificates.key.rsa2048"),
        ];
        SelectedChallengeType = ChallengeTypes[0];
        SelectedKeyAlgorithm = KeyAlgorithms[0];
    }

    public string CurrentLanguage => _language.CurrentLanguage;

    public ObservableCollection<CertificateRenewalRunRow> RenewalRuns { get; } = [];
    [ObservableProperty] private CertificateStatusText _renewalRunsStatus;
    [ObservableProperty] private bool _isRenewalRunsLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRun), nameof(SelectedRunSummary))]
    private CertificateRenewalRunRow? _selectedRun;
    public bool HasSelectedRun => SelectedRun is not null;
    public string SelectedRunSummary => SelectedRun is { } row
        ? string.Join("   ", $"{Text("certificates.renewal.succeeded")}\u00a0{row.Succeeded}",
            $"{Text("certificates.renewal.failed")}\u00a0{row.Failed}",
            $"{Text("certificates.renewal.pending")}\u00a0{row.Pending}",
            $"{Text("certificates.renewal.cancelled")}\u00a0{row.Cancelled}")
        : string.Empty;

    [RelayCommand]
    private async Task RefreshRenewalRunsAsync(CancellationToken token)
    {
        if (IsRenewalRunsLoading) return;
        if (!HasReadPermission)
        {
            ClearRuns("certificates.permission.read_required");
            return;
        }
        IsRenewalRunsLoading = true;
        RenewalRunsStatus = Status("certificates.renewal.loading");
        try
        {
            var runs = await _client.ListRenewalRunsAsync(token);
            token.ThrowIfCancellationRequested();
            if (!HasReadPermission)
            {
                ClearRuns("certificates.permission.read_required");
                return;
            }
            var selectedId = SelectedRun?.Run.RunId;
            SelectedRun = null;
            RenewalRuns.Clear();
            foreach (var run in runs.OrderByDescending(run => run.StartedAt))
                RenewalRuns.Add(new CertificateRenewalRunRow(run, _language));
            SelectedRun = RenewalRuns.FirstOrDefault(row => row.Run.RunId == selectedId);
            RenewalRunsStatus = runs.Count == 0 ? Status("certificates.renewal.empty") : default;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { RenewalRunsStatus = default; }
        catch (Exception exception) when (RenewalRuns.Count > 0 && CanRetainReadResults(exception))
        {
            RenewalRunsStatus = Status("certificates.status.stale");
        }
        catch (Exception) { ClearRuns("certificates.renewal.unavailable"); }
        finally { IsRenewalRunsLoading = false; }
    }

    private void ClearRuns(string reason)
    {
        SelectedRun = null;
        RenewalRuns.Clear();
        RenewalRunsStatus = Status(reason);
    }

    private bool CanRetainReadResults(Exception exception) => HasReadPermission &&
        exception is HttpRequestException { StatusCode: null or >= System.Net.HttpStatusCode.InternalServerError }
            or IOException or TaskCanceledException;

    public async Task<string> LoadRenewalHistoryAsync(Guid id)
    {
        if (!HasReadPermission) return Text("certificates.permission.read_required");
        var attempts = await _client.GetRenewalHistoryAsync(id, WorkspaceLifetime);
        if (!HasReadPermission) return Text("certificates.permission.read_required");
        if (attempts.Any(row => row.Operation.CertificateId != id || row.Operation.Kind != "renew"))
            return Text("certificates.error.request_failed");
        if (attempts.Count == 0) return Text("certificates.renewal.empty");
        return string.Join(Environment.NewLine + Environment.NewLine, attempts.Select(attempt =>
        {
            var op = attempt.Operation;
            var text = Format("certificates.renewal.record",
                Text(attempt.Automatic ? "certificates.renewal.automatic" : "certificates.renewal.manual"),
                Text("certificates.renewal.state." + op.State.ToString().ToLowerInvariant()),
                op.StartedAt?.ToLocalTime().ToString("g") ?? "—", op.CompletedAt?.ToLocalTime().ToString("g") ?? "—");
            return string.IsNullOrWhiteSpace(op.ProblemCode) ? text : text + Environment.NewLine + ProblemText(op.ProblemCode);
        }));
    }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand), nameof(RenewCommand), nameof(RevokeCommand), nameof(DeleteCommand), nameof(AuthorizeUninstallCommand))]
    private bool _isListStale;
    public bool CanCreateCertificate => CanManage;
    public bool HasFingerprint => !string.IsNullOrWhiteSpace(SelectedCertificate?.FingerprintSha256);
    public bool HasSelectedCertificate => SelectedCertificate is not null;
    public ObservableCollection<CertificateDto> Certificates { get; } = [];
    public DataGridCollectionView VisibleCertificates { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCertificateFilter))]
    private string _certificateFilter = string.Empty;
    public bool HasCertificateFilter => !string.IsNullOrEmpty(CertificateFilter);
    public bool NoCertificateMatches => Certificates.Count > 0 && VisibleCertificates.Count == 0;

    private long _selectionRevision;
    partial void OnSelectedCertificateChanged(CertificateDto? value) => _selectionRevision++;
    partial void OnCertificateFilterChanged(string value)
    {
        _selectionRevision++;
        var terms = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var selection = SelectedCertificate;
        VisibleCertificates.Filter = terms.Length == 0 ? null : item =>
        {
            var row = (CertificateDto)item;
            return terms.All(term => row.PrimaryDomain.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.SubjectAlternativeNames.Any(name => name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                row.Issuer?.Contains(term, StringComparison.OrdinalIgnoreCase) == true ||
                row.SerialNumber?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);
        };
        SelectedCertificate = selection != null && VisibleCertificates.Contains(selection) ? selection : null;
        NotifyFilterResults();
    }

    private bool _replacingList;
    private void RefreshRows()
    {
        var selected = SelectedCertificate;
        VisibleCertificates.Refresh();
        SelectedCertificate = selected != null && VisibleCertificates.Contains(selected) ? selected : null;
        NotifyFilterResults();
        OnPropertyChanged(nameof(ExpiryRows));
    }

    private void NotifyFilterResults()
    {
        OnPropertyChanged(nameof(NoCertificateMatches));
        OnPropertyChanged(nameof(ListStatusText));
    }

    public CertificateStatusText ListStatusText =>
        StatusText.Key == "certificates.status.ready" && VisibleCertificates.Filter != null
            ? Status("certificates.filter_count", VisibleCertificates.Count, Certificates.Count)
            : StatusText;

    internal void RevealCertificate(CertificateDto certificate)
    {
        if (!VisibleCertificates.Contains(certificate)) CertificateFilter = string.Empty;
        SelectedCertificate = certificate;
    }

    public IReadOnlyList<CertificateExpiryRow> ExpiryRows => Certificates
        .Where(c => c.NotAfter.HasValue && c.Status != CertificateStatus.Revoked)
        .OrderBy(c => c.NotAfter).ThenBy(c => c.PrimaryDomain, StringComparer.OrdinalIgnoreCase)
        .Take(5)
        .Select(c => new CertificateExpiryRow(c, c.NotAfter!.Value.ToLocalTime(),
            Text("certificates.status_value." + c.Status.ToString().ToLowerInvariant())))
        .ToArray();
    public IReadOnlyList<CertificateOption<CertificateChallengeType>> ChallengeTypes { get; }
    public IReadOnlyList<CertificateOption<CertificateKeyAlgorithm>> KeyAlgorithms { get; }

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(DeployCommand), nameof(RenewCommand), nameof(RevokeCommand), nameof(DeleteCommand), nameof(AuthorizeUninstallCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelectedCertificate), nameof(HasFingerprint))]
    [NotifyPropertyChangedFor(nameof(SelectedCertificateDomains))]
    [NotifyPropertyChangedFor(nameof(SelectedRenewalText))]
    private CertificateDto? _selectedCertificate;
    public string SelectedCertificateDomains => SelectedCertificate is { } certificate ? string.Join(", ", certificate.SubjectAlternativeNames) : string.Empty;
    public string SelectedRenewalText
    {
        get
        {
            if (SelectedCertificate is not { } certificate) return Text("certificates.renewal.select");
            if (certificate.Kind == CertificateKind.Imported) return Text("certificates.renewal.imported");
            if (certificate.Kind == CertificateKind.SelfSigned) return Text("certificates.renewal.self_signed");
            if (certificate.Renewal is not { } renewal) return Text("certificates.renewal.unavailable");
            var lines = new List<string> { Text(renewal.AutomaticEnabled ? "certificates.renewal.enabled" : "certificates.renewal.disabled") };
            if (certificate.RenewalWindowStart is { } start && certificate.RenewalWindowEnd is { } end)
                lines.Add(Format("certificates.renewal.window", start.ToLocalTime().ToString("g"), end.ToLocalTime().ToString("g")));
            if (certificate.LastRenewalAt is { } success) lines.Add(Format("certificates.renewal.last_success", success.ToLocalTime().ToString("g")));
            if (renewal.RetryExhausted) lines.Add(Format("certificates.renewal.exhausted", renewal.ConsecutiveFailures));
            else if (renewal.RetryAfter is { } retry) lines.Add(Format("certificates.renewal.retry", retry.ToLocalTime().ToString("g")));
            if (renewal.Attempts.Count == 0) lines.Add(Text("certificates.renewal.empty"));
            foreach (var attempt in renewal.Attempts)
            {
                var operation = attempt.Operation;
                lines.Add(Format("certificates.renewal.record", Text(attempt.Automatic ? "certificates.renewal.automatic" : "certificates.renewal.manual"),
                    Text("certificates.renewal.state." + operation.State.ToString().ToLowerInvariant()), operation.StartedAt?.ToLocalTime().ToString("g") ?? "—", operation.CompletedAt?.ToLocalTime().ToString("g") ?? "—"));
                if (!string.IsNullOrWhiteSpace(operation.ProblemCode)) lines.Add(ProblemText(operation.ProblemCode));
            }
            return string.Join(Environment.NewLine, lines);
        }
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListStatusText))]
    private CertificateStatusText _statusText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasEditorStatus))]
    private CertificateStatusText _editorStatus;
    public bool HasEditorStatus => !string.IsNullOrWhiteSpace(EditorStatus.Resolve());
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasOperationActivity))]
    private CertificateStatusText _operationText;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(PreflightCommand), nameof(RequestCommand), nameof(DeployCommand), nameof(RenewCommand), nameof(RevokeCommand), nameof(DeleteCommand), nameof(AuthorizeUninstallCommand))]
    [NotifyPropertyChangedFor(nameof(CanCreateCertificate))]
    private bool _isLoading;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(PreflightCommand), nameof(RequestCommand), nameof(DeployCommand), nameof(RenewCommand), nameof(RevokeCommand), nameof(DeleteCommand), nameof(AuthorizeUninstallCommand), nameof(CancelOperationCommand))]
    [NotifyPropertyChangedFor(nameof(CanCreateCertificate))]
    private bool _isOperationRunning;
    public bool CanEditCertificateDraft => !IsLoading && !IsOperationRunning;
    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(CanEditCertificateDraft));
    partial void OnIsOperationRunningChanged(bool value) => OnPropertyChanged(nameof(CanEditCertificateDraft));
    [ObservableProperty] private string _domains = string.Empty;
    [ObservableProperty] private string _contactEmail = string.Empty;
    [ObservableProperty] private CertificateOption<CertificateChallengeType>? _selectedChallengeType;
    [ObservableProperty] private CertificateOption<CertificateKeyAlgorithm>? _selectedKeyAlgorithm;
    [ObservableProperty] private bool _acceptedTerms;
    [ObservableProperty] private bool _publicReachabilityConfirmed;
    [ObservableProperty] private string _selfSignedDomains = string.Empty;
    [ObservableProperty] private int _selfSignedValidityDays = 365;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPreflightResult))]
    private CertificateStatusText _preflightText;

    private long _preflightVersion;
    public bool UsesDnsChallenge => SelectedChallengeType?.Value == CertificateChallengeType.Dns01;
    public bool UsesHttpChallenge => SelectedChallengeType?.Value is
        CertificateChallengeType.DirectHttp01 or CertificateChallengeType.WebRootHttp01;

    partial void OnDomainsChanged(string value) => ResetPreflight();
    partial void OnSelfSignedDomainsChanged(string value) => EditorStatus = default;
    partial void OnSelfSignedValidityDaysChanged(int value) => EditorStatus = default;
    partial void OnContactEmailChanged(string value) => EditorStatus = default;
    partial void OnSelectedKeyAlgorithmChanged(CertificateOption<CertificateKeyAlgorithm>? value) => EditorStatus = default;
    partial void OnAcceptedTermsChanged(bool value) => EditorStatus = default;
    partial void OnPublicReachabilityConfirmedChanged(bool value) => EditorStatus = default;

    partial void OnSelectedChallengeTypeChanged(CertificateOption<CertificateChallengeType>? value)
    {
        OnPropertyChanged(nameof(UsesHttpChallenge));
        OnPropertyChanged(nameof(UsesDnsChallenge));
        ResetPreflight();
    }

    internal void ResetPreflight()
    {
        ++_preflightVersion;
        PreflightText = default;
        EditorStatus = default;
        PublicReachabilityConfirmed = false;
    }

    public bool HasOperationActivity => !string.IsNullOrWhiteSpace(OperationText);
    public bool HasPreflightResult => !string.IsNullOrWhiteSpace(PreflightText);

    public async Task StartAsync() => await RefreshAsync();

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (IsLoading) return;
        if (!HasReadPermission)
        {
            ClearList();
            StatusText = Status("certificates.permission.read_required");
            return;
        }

        IsLoading = true;
        StatusText = Status("certificates.status.loading");
        try
        {
            var certificates = await _client.ListAsync(WorkspaceLifetime);
            if (!HasReadPermission)
            {
                ClearList();
                StatusText = Status("certificates.permission.read_required");
                return;
            }
            var selectedId = SelectedCertificate?.Id;
            _replacingList = true;
            try
            {
                ClearList();
                foreach (var certificate in certificates) Certificates.Add(certificate);
            }
            finally
            {
                _replacingList = false;
                RefreshRows();
            }
            SelectedCertificate = Certificates.FirstOrDefault(certificate => certificate.Id == selectedId && VisibleCertificates.Contains(certificate));
            StatusText = certificates.Count == 0
                ? Status("certificates.status.empty")
                : Status("certificates.status.ready", certificates.Count);
        }
        catch (Exception exception) when (Certificates.Count > 0 && CanRetainReadResults(exception))
        {
            IsListStale = true;
            StatusText = Status("certificates.status.stale");
        }
        catch (Exception)
        {
            ClearList();
            StatusText = Status("certificates.status.failed", Text("certificates.error.request_failed"));
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ClearList()
    {
        SelectedCertificate = null;
        Certificates.Clear();
        IsListStale = false;
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task PreflightAsync()
    {
        if (!CanManage) return;
        EditorStatus = default;
        if (!TryParseDomains(out var domains)) { PreflightText = default; return; }
        if (SelectedChallengeType is not { } challengeType)
        {
            PreflightText = Status("certificates.validation.challenge_required");
            return;
        }
        IsLoading = true;
        var version = ++_preflightVersion;
        PreflightText = Status("certificates.preflight.running");
        try
        {
            var result = await _client.PreflightAsync(new CertificatePreflightRequest(domains, challengeType.Value), WorkspaceLifetime);
            if (version == _preflightVersion && HasManagePermission) PreflightText = FormatPreflight(result);
        }
        catch (CertificateApiException exception)
        {
            if (version == _preflightVersion) PreflightText = Status("certificates.preflight.failed", ProblemText(exception.ProblemCode));
        }
        catch (Exception)
        {
            if (version == _preflightVersion) PreflightText = Status("certificates.preflight.failed", Text("certificates.error.request_failed"));
        }
        finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRequest))]
    private async Task RequestAsync() => await TryRequestCertificateAsync();

    /// <summary>Runs the request flow for the request dialog and reports whether issuance succeeded.</summary>
    public async Task<bool> TryRequestCertificateAsync()
    {
        if (!CanEditCertificateDraft) return false;
        if (!HasManagePermission) return ReportEditorError(Status("certificates.permission.manage_required"));
        EditorStatus = default;
        if (!TryParseDomains(out var domains)) return false;
        if (string.IsNullOrWhiteSpace(ContactEmail))
        {
            return ReportEditorError(Status("certificates.validation.email_required"), nameof(ContactEmail));
        }
        if (SelectedChallengeType is not { } challengeType)
        {
            return ReportEditorError(Status("certificates.validation.challenge_required"), nameof(SelectedChallengeType));
        }
        if (SelectedKeyAlgorithm is not { } keyAlgorithm)
        {
            return ReportEditorError(Status("certificates.validation.key_algorithm_required"), nameof(SelectedKeyAlgorithm));
        }
        if (!AcceptedTerms)
        {
            return ReportEditorError(Status("certificates.validation.terms_required"), nameof(AcceptedTerms));
        }

        var request = new RequestCertificateRequest(
            domains,
            challengeType.Value,
            ContactEmail.Trim(),
            AcceptedTerms,
            keyAlgorithm.Value,
            UsesHttpChallenge && PublicReachabilityConfirmed);
        var succeeded = await RunOperationAsync("issue", null, ct => _client.RequestAsync(request, ct));
        if (!succeeded) EditorStatus = OperationText;
        return succeeded;
    }

    /// <summary>Creates a locally-issued certificate without contacting an ACME provider.</summary>
    public async Task<bool> TryCreateSelfSignedCertificateAsync()
    {
        if (!CanEditCertificateDraft) return false;
        if (!HasManagePermission) return ReportEditorError(Status("certificates.permission.manage_required"));
        EditorStatus = default;
        var parsed = SelfSignedDomains.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(domain => domain.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (parsed.Length == 0)
        {
            return ReportEditorError(Status("certificates.validation.identifiers_required"), nameof(SelfSignedDomains));
        }
        if (SelectedKeyAlgorithm is not { } keyAlgorithm)
        {
            return ReportEditorError(Status("certificates.validation.key_algorithm_required"), nameof(SelectedKeyAlgorithm));
        }
        if (SelfSignedValidityDays is < 1 or > 825)
        {
            return ReportEditorError(Status("certificates.validation.validity_days_invalid"), nameof(SelfSignedValidityDays));
        }
        var request = new CreateSelfSignedCertificateRequest(parsed, keyAlgorithm.Value, SelfSignedValidityDays);
        var succeeded = await RunOperationAsync("create-self-signed", null, ct => _client.CreateSelfSignedAsync(request, ct));
        if (!succeeded) EditorStatus = OperationText;
        return succeeded;
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private Task DeployAsync() => RunOperationForSelectedAsync("deploy",
        (id, ct) => _client.DeployKestrelAsync(id, ct));

    internal event Action<string>? InvalidEditorField;

    private bool ReportEditorError(CertificateStatusText message, string? field = null)
    {
        EditorStatus = message;
        if (field is not null) InvalidEditorField?.Invoke(field);
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanRenewOrRevokeSelected))]
    private Task RenewAsync() => RunOperationForSelectedAsync("renew",
        (id, ct) => _client.RenewAsync(id, ct));

    [RelayCommand(CanExecute = nameof(CanRenewOrRevokeSelected))]
    private Task RevokeAsync() => RunOperationForSelectedAsync("revoke",
        (id, ct) => _client.RevokeAsync(id, new RevokeCertificateRequest(true), ct));

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private async Task DeleteAsync()
    {
        if (!CanActOnSelected || SelectedCertificate is not { } selected || ConfirmCertificateActionAsync is not { } confirm) return;
        CertificateDto? detail;
        IsLoading = true;
        try { detail = await _client.GetAsync(selected.Id, WorkspaceLifetime); }
        catch (Exception) { StatusText = Status("certificates.error.request_failed"); return; }
        finally { IsLoading = false; }
        if (!ReferenceEquals(selected, SelectedCertificate) || !CanActOnSelected) return;
        if (detail?.DeletionReview is not { Revision.Length: 64, VersionCount: > 0 and <= 128 } review ||
            detail.Id != selected.Id || detail.UpdatedAt != selected.UpdatedAt || detail.PrimaryDomain != selected.PrimaryDomain ||
            string.IsNullOrWhiteSpace(detail.FingerprintSha256) || detail.FingerprintSha256 != selected.FingerprintSha256)
        {
            StatusText = Status("certificates.problem.removal_changed");
            return;
        }
        var action = Text("certificates.operation.delete");
        var impact = Text(review.IsDefault ? "certificates.delete.default" :
            review.Registered ? "certificates.delete.registered" : "certificates.delete.unbound");
        if (!await confirm(Format("certificates.confirm.delete", detail.PrimaryDomain),
                Format("certificates.confirm.delete_message", detail.FingerprintSha256, review.VersionCount, impact), action) ||
            !ReferenceEquals(selected, SelectedCertificate) || !CanActOnSelected) return;
        await RunOperationAsync("delete", selected.Id, ct => _client.DeleteAsync(selected.Id, new(true, review.Revision), ct));
    }

    public Func<CertificateDto[], Func<bool>, Task<CertificateDto[]?>>? PickUninstallCertificatesAsync { get; set; }
    public Func<IReadOnlyList<CertificateUninstallAuthorization>, Func<bool>, Task>? ShowUninstallAuthorizationAsync { get; set; }
    public CancellationToken WorkspaceLifetime { get; set; }

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private async Task AuthorizeUninstallAsync()
    {
        if (!CanActOnSelected || WorkspaceLifetime.IsCancellationRequested || SelectedCertificate is not { } selected ||
            ConfirmCertificateActionAsync is not { } confirm || ShowUninstallAuthorizationAsync is not { } show) return;
        var revision = _selectionRevision;
        var candidates = VisibleCertificates.Cast<CertificateDto>().ToArray();
        if (!candidates.Any(row => ReferenceEquals(row, selected))) return;
        bool Current() => !WorkspaceLifetime.IsCancellationRequested && HasManagePermission && !IsListStale &&
            revision == _selectionRevision && ReferenceEquals(selected, SelectedCertificate) && !IsOperationRunning;
        var issued = new List<CertificateUninstallAuthorization>();
        string? status = "certificates.uninstall_failed";
        IsLoading = true;
        try
        {
            CertificateDto[]? targets = [selected];
            if (candidates.Length > 1)
            {
                if (PickUninstallCertificatesAsync == null) return;
                targets = await PickUninstallCertificatesAsync(candidates.ToArray(), Current);
                if (targets == null) { status = null; return; }
            }
            if (!Current() || targets.Length is not (> 0 and <= 16) ||
                targets.Select(row => row.Id).Distinct().Count() != targets.Length ||
                targets.Any(row => !candidates.Any(item => ReferenceEquals(row, item)))) return;

            var reviews = new List<CertificateUninstallReview>();
            var deadline = DateTimeOffset.MaxValue;
            foreach (var row in targets)
            {
                if (!Current() || deadline <= DateTimeOffset.UtcNow) return;
                var review = await _client.ReviewUninstallAsync(row.Id, WorkspaceLifetime);
                var expires = DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds);
                if (!Current() || review.CertificateId != row.Id || review.PrimaryDomain != row.PrimaryDomain ||
                    string.IsNullOrWhiteSpace(row.FingerprintSha256) || review.FingerprintSha256 != row.FingerprintSha256 ||
                    review.Material is not { Revision.Length: 64, VersionCount: > 0 and <= 128 } material ||
                    !material.Revision.All(char.IsAsciiHexDigitUpper) || (material.IsDefault && !material.Registered) ||
                    !Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
                    reviews.Any(r => r.PlanId == review.PlanId) ||
                    review.Proof is not { Length: 64 } || !review.Proof.All(char.IsAsciiHexDigitUpper) ||
                    expires > DateTimeOffset.UtcNow.AddMinutes(5).AddSeconds(5)) return;
                if (expires < deadline) deadline = expires;
                if (deadline <= DateTimeOffset.UtcNow) return;
                var impact = Text(material.IsDefault ? "certificates.delete.default" :
                    material.Registered ? "certificates.delete.registered" : "certificates.delete.unbound");
                var action = Text("certificates.uninstall");
                if (!await confirm(action, Format("certificates.uninstall_confirm", review.PrimaryDomain, material.VersionCount,
                    impact, review.FingerprintSha256, review.PlanId), action))
                {
                    status = null;
                    return;
                }
                reviews.Add(review);
            }

            bool Valid() => Current() && deadline > DateTimeOffset.UtcNow;
            foreach (var review in reviews)
            {
                if (!Valid()) return;
                // Elevation is scoped to the individual review. Never retry a lost reply.
                status = "certificates.uninstall_uncertain";
                var grant = await _client.AuthorizeUninstallAsync(new(review, true), WorkspaceLifetime);
                if (!CertificateApiRoutes.IsUninstallAuthorization(grant.AuthorizationId) ||
                    grant.AuthorizationId[4..36] != review.CertificateId.ToString("N")) return;
                issued.Add(grant);
                status = "certificates.uninstall_failed";
                if (grant.ExpiresAt < deadline) deadline = grant.ExpiresAt;
                if (!Valid() || grant.PlanId != review.PlanId || grant.CertificateId != review.CertificateId ||
                    grant.ExpiresAt > DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds)) return;
            }
            await show(issued.ToArray(), Valid);
            status = "certificates.uninstall_closed";
        }
        catch (Exception)
        {
            // Do not include request details or retry a potentially issued grant.
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            async Task<bool> RevokeAsync(CertificateUninstallAuthorization grant)
            {
                try { return await _client.RevokeUninstallAsync(new(grant.AuthorizationId), timeout.Token); }
                catch (Exception) { return false; }
            }
            var revoked = await Task.WhenAll(issued.Select(RevokeAsync));
            if (revoked.Contains(false)) status = "certificates.uninstall_uncertain";
            IsLoading = false;
            if (status != null && !WorkspaceLifetime.IsCancellationRequested) StatusText = Status(status);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private async Task CancelOperationAsync() => await CancelActiveOperationAsync();

    /// <summary>Requests cancellation while continuing to observe the same server operation until its real terminal state.</summary>
    public async Task CancelActiveOperationAsync()
    {
        if (!CanCancelOperation || _operationCts is not { } observation || _activeOperation is not { } original) return;
        _cancelRequested = true;
        CancelOperationCommand.NotifyCanExecuteChanged();
        try
        {
            var operation = await _client.CancelOperationAsync(original.OperationId, observation.Token);
            if (operation == null || !Matches(original, operation)) throw new InvalidOperationException("Cancellation receipt is unavailable.");
            if (ReferenceEquals(_operationCts, observation) && CanObserve(original))
                OperationText = Status("certificates.operation.progress", OperationName(operation.Kind), OperationStage(operation.Stage));
        }
        catch (Exception)
        {
            if (ReferenceEquals(_operationCts, observation) && CanObserve(original) && !observation.IsCancellationRequested)
            {
                _cancelRequested = false;
                StatusText = Status("certificates.operation.cancel_request_failed");
                CancelOperationCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private async Task RunOperationForSelectedAsync(string kindKey, Func<Guid, CancellationToken, Task<CertificateOperationDto>> start)
    {
        bool Allowed() => kindKey is "renew" or "revoke" ? CanRenewOrRevokeSelected : CanActOnSelected;
        if (!Allowed() || SelectedCertificate is not { } target) return;
        var action = Text($"certificates.operation.{kindKey}");
        if (kindKey == "revoke")
        {
            if (ConfirmCertificateActionAsync is not { } confirm) return;
            var identity = target.FingerprintSha256 ?? target.Thumbprint ?? target.Id.ToString();
            if (!await confirm(Format($"certificates.confirm.{kindKey}", target.PrimaryDomain),
                    Format($"certificates.confirm.{kindKey}_message", identity), action)) return;
            if (!ReferenceEquals(target, SelectedCertificate) || !Allowed()) return;
        }
        await RunOperationAsync(kindKey == "deploy" ? "deploy-kestrel" : kindKey, target.Id, ct => start(target.Id, ct));
    }

    private bool CanObserve(CertificateOperationDto original) =>
        ReferenceEquals(_activeOperation, original) && HasManagePermission;

    private static bool Matches(CertificateOperationDto original, CertificateOperationDto? observed) =>
        observed != null && observed.OperationId == original.OperationId &&
        observed.Kind == original.Kind && observed.CertificateId == original.CertificateId;

    private async Task<bool> RunOperationAsync(string kind, Guid? target, Func<CancellationToken, Task<CertificateOperationDto>> start)
    {
        var label = OperationName(kind);
        if (IsLoading || IsOperationRunning) return false;
        if (!HasManagePermission)
        {
            StatusText = Status("certificates.permission.manage_required");
            return false;
        }

        _operationCts?.Dispose();
        _operationCts = CancellationTokenSource.CreateLinkedTokenSource(WorkspaceLifetime);
        _cancelRequested = false;
        var token = _operationCts.Token;
        OperationLog = string.Empty;
        _lastOperationLogText = string.Empty;
        IsOperationRunning = true;
        OperationText = Status("certificates.operation.starting", label);
        try
        {
            var operation = await start(token);
            if (operation is null)
            {
                OperationText = Status("certificates.operation.not_found");
                return false;
            }
            if (operation.OperationId == Guid.Empty)
            {
                OperationText = Status("certificates.operation.rejected", ProblemText(operation.ProblemCode));
                return false;
            }
            if (!HasManagePermission || operation.Kind != kind || operation.CertificateId is not { } certificateId ||
                certificateId == Guid.Empty || (target.HasValue && target != certificateId))
            {
                OperationText = Status("certificates.operation.observation_stopped", operation.OperationId);
                return false;
            }
            _activeOperation = operation;
            CancelOperationCommand.NotifyCanExecuteChanged();
            var result = await PollOperationAsync(operation, token);
            if (result == null || !CanObserve(operation))
            {
                OperationText = Status("certificates.operation.observation_stopped", operation.OperationId);
                return false;
            }
            _activeOperation = null;
            CancelOperationCommand.NotifyCanExecuteChanged();
            operation = result;
            if (IsPendingRevocation(operation))
            {
                OperationText = Status("certificates.operation.recovery_pending", operation.OperationId, ProblemText(operation.ProblemCode));
                return false;
            }
            switch (operation.State)
            {
                case CertificateOperationState.Succeeded:
                {
                    OperationText = Status("certificates.operation.succeeded", label);
                    if (kind != "delete") await SelectCertificateAsync(certificateId, token);
                    await RefreshAsync();
                    return true;
                }
                case CertificateOperationState.Cancelled:
                    OperationText = Status("certificates.operation.cancelled");
                    break;
                default:
                    OperationText = Status("certificates.operation.failed", label, ProblemText(operation.ProblemCode));
                    break;
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            OperationText = Status("certificates.operation.observation_stopped", _activeOperation?.OperationId.ToString("D") ?? "—");
            return false;
        }
        catch (CertificateApiException exception)
        {
            OperationText = Status("certificates.operation.failed", label, ProblemText(exception.ProblemCode));
            return false;
        }
        catch (Exception)
        {
            OperationText = Status("certificates.operation.exception", label, Text("certificates.error.request_failed"));
            return false;
        }
        finally
        {
            IsOperationRunning = false;
            _activeOperation = null;
            _operationCts?.Dispose();
            _operationCts = null;
        }
    }

    private async Task<CertificateOperationDto?> PollOperationAsync(CertificateOperationDto original, CancellationToken token)
    {
        var operation = original;
        while ((operation.State is CertificateOperationState.Queued or CertificateOperationState.Running) && !IsPendingRevocation(operation))
        {
            OperationText = Status("certificates.operation.progress", OperationName(operation.Kind), OperationStage(operation.Stage));
            await Task.Delay(PollInterval, token);
            if (!CanObserve(original)) return null;
            CertificateOperationDto? updated;
            try { updated = await _client.GetOperationAsync(original.OperationId, token); }
            catch (Exception) { return null; } // Observation loss is not a terminal server failure.
            if (!CanObserve(original) || updated == null || !Matches(original, updated)) return null;
            operation = updated;
        }
        return operation;
    }

    private static bool IsPendingRevocation(CertificateOperationDto operation) =>
        operation.Stage is "revocation-recovery-required" or "revocation-cleanup-required";

    private async Task SelectCertificateAsync(Guid id, CancellationToken ct)
    {
        var match = Certificates.FirstOrDefault(c => c.Id == id);
        if (match is not null) { RevealCertificate(match); return; }
        try
        {
            var fresh = await _client.GetAsync(id, ct);
            if (HasReadPermission && fresh?.Id == id) { Certificates.Add(fresh); RevealCertificate(fresh); }
        }
        catch (Exception) { /* selection is best-effort; RefreshAsync already re-reads the list */ }
    }

    private bool TryParseDomains(out IReadOnlyList<string> domains)
    {
        var parsed = Domains.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (parsed.Length == 0)
        {
            domains = Array.Empty<string>();
            return ReportEditorError(Status("certificates.validation.domains_required"), nameof(Domains));
        }
        domains = parsed;
        return true;
    }

    /// <summary>
    /// Composes the multi-line preflight report as a decomposable value rather than one resolved
    /// string, so the whole block re-localizes when the display language changes.
    /// </summary>
    private CertificateStatusText FormatPreflight(CertificatePreflightResultDto result)
    {
        if (!result.CanProceed)
            return Status("certificates.preflight.cannot_proceed", ProblemText(result.ProblemCode));
        var lines = new List<CertificateStatusText> { Status("certificates.preflight.can_proceed") };
        if (result.Port80Available is { } port80)
            lines.Add(Status(port80 ? "certificates.preflight.port80_available" : "certificates.preflight.port80_unavailable"));
        if (result.RequiresAdministrator)
            lines.Add(Status("certificates.preflight.requires_admin"));
        foreach (var domain in result.Domains ?? [])
        {
            if (!string.IsNullOrEmpty(domain.ProblemCode))
                lines.Add(Status("certificates.preflight.domain_problem", domain.Domain, ProblemText(domain.ProblemCode)));
        }
        if (result.RequiresPublicReachabilityConfirmation)
            lines.Add(Status("certificates.preflight.confirm_reachability"));
        return CertificateStatusText.Join("\n", lines);
    }

    private bool HasReadPermission => !WorkspaceLifetime.IsCancellationRequested && _isConnectionCurrent() &&
        _permissions.IsGranted(AppPermissions.ServerCertificatesRead);
    private bool HasManagePermission => HasReadPermission && _permissions.IsGranted(AppPermissions.ServerCertificatesManage);
    private bool CanRefresh => HasReadPermission && !IsLoading && !IsOperationRunning;
    private bool CanManage => HasManagePermission && !IsLoading && !IsOperationRunning;
    private bool CanRequest => CanManage;
    private bool CanActOnSelected => !IsListStale && CanManage && SelectedCertificate is not null;
    private bool CanRenewOrRevokeSelected => CanActOnSelected && SelectedCertificate is { Kind: CertificateKind.Acme } certificate && certificate.Status != CertificateStatus.Revoked;
    private bool CanCancelOperation => HasManagePermission && IsOperationRunning && _activeOperation is not null && !_cancelRequested;

    private string OperationName(string? kind) => kind switch
    {
        "issue" => Text("certificates.operation.request"),
        "create-self-signed" => Text("certificates.operation.create_self_signed"),
        "deploy-kestrel" => Text("certificates.operation.deploy"),
        "renew" => Text("certificates.operation.renew"),
        "revoke" => Text("certificates.operation.revoke"),
        "delete" => Text("certificates.operation.delete"),
        _ => Text("certificates.operation.unknown"),
    };

    private string OperationStage(string? stage) => stage switch
    {
        "queued" => Text("certificates.operation.stage.queued"),
        "running" => Text("certificates.operation.stage.running"),
        "issue" => Text("certificates.operation.stage.issuing"),
        "create-self-signed" => Text("certificates.operation.stage.creating_self_signed"),
        "deploy-kestrel" => Text("certificates.operation.stage.deploying"),
        "renew" => Text("certificates.operation.stage.renewing"),
        "revoke" or "revocation-dispatched" => Text("certificates.operation.stage.revoking"),
        "revocation-confirmed" or "revocation-cleanup-required" => ProblemText("certificate.revocation_cleanup_required"),
        "revocation-recovery-required" => ProblemText("certificate.revocation_recovery_required"),
        "delete" => Text("certificates.operation.stage.deleting"),
        "cancelled" => Text("certificates.operation.stage.cancelled"),
        "cancel-requested" => Text("certificates.operation.stage.cancel_requested"),
        "interrupted" => Text("certificates.operation.stage.interrupted"),
        _ => Text("certificates.operation.stage.unknown"),
    };

    private string ProblemText(string? problemCode)
    {
        if (problemCode == "elevation-required") return Text("certificates.problem.elevation_required");
        if (string.IsNullOrWhiteSpace(problemCode) || !problemCode.StartsWith("certificate.", StringComparison.Ordinal))
            return Text("certificates.problem.unknown");
        return Text($"certificates.problem.{problemCode["certificate.".Length..]}", Text("certificates.problem.unknown"));
    }

    private CertificateOption<TValue> Option<TValue>(TValue value, string labelKey) where TValue : struct => new(value, Status(labelKey));

    // ACME issuance can take tens of seconds; poll gently to avoid hammering the host.
    private string Text(string key, string? fallback = null) => CertificateLocalization.Resolve(_language, key, fallback);

    private string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Text(key), arguments);

    private CertificateStatusText Status(string key, params object?[] arguments) =>
        new(() => arguments.Length == 0 ? Text(key) : Format(key, arguments)) { Key = key };

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args) => OnPropertyChanged(string.Empty);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
}

/// <summary>Strongly-typed choice for a combo box. Keeps the enum value while showing a localized label.</summary>
public sealed record CertificateOption<TValue>(TValue Value, CertificateStatusText LocalizedLabel) where TValue : struct
{
    public string Label => LocalizedLabel.Resolve();
}

public sealed record CertificateRenewalRunRow(CertificateRenewalRunDto Run, ISystemLanguage Language)
{
    public DateTimeOffset StartedAt => Run.StartedAt.ToLocalTime();
    public DateTimeOffset? CompletedAt => Run.CompletedAt?.ToLocalTime();
    public string Source => CertificateLocalization.Resolve(Language, Run.Automatic ? "certificates.renewal.auto_source" : "certificates.renewal.manual_source");
    public int Succeeded => Run.Succeeded;
    public int Failed => Run.Failed;
    public int Pending => Run.Pending;
    public int Cancelled => Run.Cancelled;
}

public sealed record CertificateExpiryRow(CertificateDto Certificate, DateTimeOffset Expires, string Status);
