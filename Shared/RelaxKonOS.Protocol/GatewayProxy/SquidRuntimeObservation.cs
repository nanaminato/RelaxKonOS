using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.GatewayProxy;

// Fixed Helper probe. PackagePending only reports the component package ledger's signal.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidRuntimeSample(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidServiceState>))] SquidServiceState Service,
    string? Instance = null, SquidRecoveryInventory? Recovery = null, bool? PackagePending = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Enum.IsDefined(Service) &&
            (Service is SquidServiceState.Running or SquidServiceState.Stopped
                ? Instance is { Length: 64 } && Instance.All(char.IsAsciiHexDigitUpper) : Instance == null) &&
            (Service != SquidServiceState.Unsupported || Recovery == null && PackagePending == null));
        Recovery?.OnDeserialized();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidRuntimeObservation(
    [property: JsonRequired] ObservationSummary Summary,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidServiceState>))] SquidServiceState Service,
    [property: JsonRequired] string Validation,
    [property: JsonRequired] string ProxyRequests,
    string? InstanceRef = null, SquidRecoveryInventory? Recovery = null, bool? PackagePending = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Summary != null && Validation == "not_observed" && ProxyRequests == "not_observed");
        Summary.OnDeserialized();
        var expected = Summarize(new(Service, InstanceRef, Recovery, PackagePending), Summary.ObservedAtUtc);
        ObservationGuard.Require(Summary.Outcome == expected.Outcome && Summary.Sources.Count == expected.Sources.Count &&
            expected.Sources.All(source => Summary.Sources.Any(actual => actual.SourceId == source.SourceId &&
                actual.Status == source.Status && actual.Issues.SequenceEqual(source.Issues))));
    }

    public static ObservationSummary Summarize(SquidRuntimeSample sample, DateTimeOffset observedAtUtc)
    {
        sample.OnDeserialized();
        var sources = new List<ObservationSource>();
        void Add(string name, bool available, string problem) => sources.Add(available
            ? new(name, ObservationSourceStatus.Succeeded, [])
            : new(name, ObservationSourceStatus.Failed, [new(name, problem, true)]));
        void Journal(string name, SquidRecoveryEvidence? evidence)
        {
            if (evidence == null) { Add(name, false, "unavailable"); return; }
            var issues = new List<ObservationIssue>();
            if (evidence.Journal == SquidJournalState.Unknown) issues.Add(new(name, "journal_unknown", true));
            if (evidence.Journal == SquidJournalState.Conflict) issues.Add(new(name, "journal_conflict", false));
            if (evidence.Marker == SquidMarkerState.Unknown) issues.Add(new(name, "marker_unknown", true));
            sources.Add(new(name, evidence is { Journal: SquidJournalState.Unknown, Marker: SquidMarkerState.Unknown }
                ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded, issues));
        }
        if (sample.Service == SquidServiceState.Unsupported)
            sources.Add(new("squid.service", ObservationSourceStatus.Unsupported, [new("squid.service", "unsupported", false)]));
        else
        {
            Add("squid.service", sample.Service != SquidServiceState.Unknown, "service_unknown");
            Journal("squid.publication", sample.Recovery?.Publication);
            Add("squid.listener", sample.Recovery?.Listener is SquidMarkerState.Missing or SquidMarkerState.Present, "marker_unknown");
            Journal("squid.lifecycle", sample.Recovery?.Lifecycle);
            Journal("squid.account", sample.Recovery?.Account);
            Add("squid.package", sample.PackagePending.HasValue, "package_unknown");
            if (sample.Recovery?.Publication.Journal == SquidJournalState.Pending)
                Add("squid.publication_file", sample.Recovery.CurrentFile != SquidPublicationMatch.Unknown, "file_unknown");
        }
        return ObservationSummary.Create(observedAtUtc, sources);
    }
}
