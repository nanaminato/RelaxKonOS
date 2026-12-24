using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.App.Squid;

public sealed record SquidObservationRow(int Order, string Location, string Declaration);

public sealed partial class SquidObservationViewModel : ObservableObject, IDisposable
{
    private readonly IServerSquidObservation client;
    private readonly ISystemLanguage language;
    private readonly CancellationTokenSource lifetime = new();
    private SquidWorkspaceObservation? snapshot;
    private bool disposed, busy;
    private string? problem;

    public SquidObservationViewModel(IServerSquidObservation client, ISystemLanguage language)
    {
        this.client = client;
        this.language = language;
        language.LanguageChanged += Changed;
    }

    public Func<string, string> Labels => key => SquidLocalization.Resolve(language, key, key);
    private string Label(string key) => Labels("squid.observe." + key);
    private string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Label(key), args);
    public IReadOnlyList<SquidObservationRow> Rows { get; private set; } = [];
    public bool HasEvidence => snapshot != null;
    public string Problem => busy ? Label("loading") : problem == null ? "" : Labels(problem);
    public string Service => Labels(snapshot?.Runtime?.Service switch
    {
        SquidServiceState.Stopped => "squid.stopped",
        SquidServiceState.Running => "squid.running",
        SquidServiceState.Unsupported => "squid.state.unsupported",
        SquidServiceState.Absent => "squid.observe.absent",
        _ => "squid.state.unavailable"
    });
    public string Coverage => snapshot?.Configuration switch
    {
        { Service: SquidServiceState.Absent } => Label("absent"),
        { Directives.Summary.Outcome: ObservationOutcome.Unsupported } => Labels("squid.unsupported"),
        { Directives.Summary.Outcome: ObservationOutcome.Partial } => Format("partial", Rows.Count),
        { Directives.Summary.Outcome: ObservationOutcome.Complete } => Rows.Count == 0 ? Label("empty") : Format("complete", Rows.Count),
        _ => Labels("squid.unavailable")
    };
    public string Authentication => Format("authentication", snapshot?.Configuration?.Authentication switch
    {
        SquidAuthenticationSource.NcsaFile => Label("ncsa"),
        SquidAuthenticationSource.Undeclared => Label("undeclared"),
        _ => Labels("squid.state.unavailable")
    });
    public string Recovery
    {
        get
        {
            if (snapshot?.Runtime is not { } runtime) return Labels("squid.unavailable");
            if (runtime.Service == SquidServiceState.Unsupported) return Labels("squid.unsupported");
            var inventory = runtime.Recovery;
            string Domain(string name, SquidRecoveryEvidence? evidence)
            {
                var journal = evidence?.Journal ?? SquidJournalState.Unknown;
                var marker = evidence?.Marker ?? SquidMarkerState.Unknown;
                return $"{Label(name)} · {Label("journal." + journal)} · {Label("marker." + marker)}";
            }
            var lines = new List<string>
            {
                Domain("publication", inventory?.Publication),
                Label("listener_marker") + " · " + Label("marker." + (inventory?.Listener ?? SquidMarkerState.Unknown)),
                Domain("lifecycle", inventory?.Lifecycle),
                Domain("account", inventory?.Account),
                Label("package") + " · " + Label(runtime.PackagePending switch
                {
                    true => "journal.Pending", false => "no_signal", null => "journal.Unknown"
                })
            };
            if (inventory?.Publication.Journal == SquidJournalState.Pending)
                lines.Add(Label("file." + inventory.CurrentFile));
            return string.Join("\n", lines);
        }
    }

    private string Describe(SquidDirectiveItem item)
    {
        string Condition(SquidCondition condition) =>
            (condition.Negated ? "!" : "") + (condition.BuiltIn ?? $"ACL #{condition.Group}");
        return item.Kind switch
        {
            SquidDirectiveKind.Include => "include",
            SquidDirectiveKind.Other when item.Category != null => item.Category,
            SquidDirectiveKind.Listener => item.Category + " · " + (item.Port?.ToString(CultureInfo.InvariantCulture) ?? Label("opaque")),
            SquidDirectiveKind.Acl when item.Group != null => $"ACL #{item.Group} · {item.Category}",
            SquidDirectiveKind.Access when item.Conditions != null =>
                $"http_access {item.Category} " + string.Join(" ", item.Conditions.Select(Condition)),
            SquidDirectiveKind.Authentication => Label("auth_directive") + " · " + (item.Category ?? Label("opaque")),
            _ => Label("opaque")
        };
    }

    private void Publish()
    {
        Rows = snapshot?.Configuration?.Directives.Items.Select(resource => new SquidObservationRow(
            resource.Value.Order, Format("location", resource.Value.Source, resource.Value.Line), Describe(resource.Value)))
            .ToArray() ?? [];
        NotifyReview();
    }

    private bool CanRefresh() => !disposed && !busy;
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (!CanRefresh()) return;
        if (snapshot == null || !client.IsCurrent(snapshot)) operation = null;
        busy = true;
        snapshot = null;
        InvalidateDraft();
        DesiredPort = "";
        problem = null;
        Publish();
        try
        {
            var value = await client.ObserveAsync(lifetime.Token);
            if (disposed) return;
            if (!client.IsCurrent(value) || value is { Configuration: null, Runtime: null })
                problem = "squid.unavailable";
            else snapshot = value;
        }
        catch (UnauthorizedAccessException) { if (!disposed) problem = "squid.observe.denied"; }
        catch (Exception) { if (!disposed) problem = "squid.unavailable"; }
        finally
        {
            busy = false;
            Publish();
        }
    }

    public void CheckScope()
    {
        if (snapshot == null) return;
        if (client.IsCurrent(snapshot))
        {
            if (review?.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                InvalidateDraft();
                problem = "squid.preview_stale";
                NotifyReview();
            }
            return;
        }
        snapshot = null;
        operation = null;
        InvalidateDraft();
        DesiredPort = "";
        problem = "squid.unavailable";
        Publish();
    }

    private void Changed(object? sender, SystemLanguageChangedEventArgs e)
    {
        CheckScope();
        Publish();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        language.LanguageChanged -= Changed;
        snapshot = null;
        InvalidateDraft();
        DesiredPort = "";
        problem = null;
        busy = false;
        lifetime.Cancel();
        lifetime.Dispose();
        Publish();
    }
}
