using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Common;

public enum ObservationOutcome { Complete = 1, Partial, Unavailable, Unsupported }
public enum ObservationSourceStatus { Succeeded = 1, Failed, Unsupported }
public enum ActionAvailability { Allowed = 1, RequiresConfirmation, Denied, Unknown }

// The global enum converter accepts integers. Observation decisions must never do so.
internal sealed class ObservationEnumConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, false)
    where T : struct, Enum;

internal static class ObservationGuard
{
    internal static void Require([DoesNotReturnIf(false)] bool condition)
    {
        if (!condition) throw new JsonException("Invalid observation contract.");
    }

    internal static bool Identifier(string? value) => value is { Length: > 0 and <= 128 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}

public sealed record ObservationIssue(
    [property: JsonRequired] string SourceId,
    [property: JsonRequired] string Code,
    [property: JsonRequired] bool Retryable) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(
        ObservationGuard.Identifier(SourceId) && ObservationGuard.Identifier(Code));
}

public sealed record ObservationSource(
    [property: JsonRequired] string SourceId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ObservationSourceStatus>))]
    ObservationSourceStatus Status,
    [property: JsonRequired] IReadOnlyList<ObservationIssue> Issues) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(ObservationGuard.Identifier(SourceId)
        && Enum.IsDefined(Status) && Issues is not null
        && (Status == ObservationSourceStatus.Succeeded || Issues.Count > 0)
        && Issues.All(i => i is not null && i.SourceId == SourceId && ObservationGuard.Identifier(i.Code)));
}

public sealed record ObservationSummary(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ObservationOutcome>))]
    ObservationOutcome Outcome,
    [property: JsonRequired] DateTimeOffset ObservedAtUtc,
    [property: JsonRequired] IReadOnlyList<ObservationSource> Sources) : IJsonOnDeserialized
{
    public static ObservationSummary Create(DateTimeOffset time, IReadOnlyList<ObservationSource> sources)
    {
        var summary = new ObservationSummary(Classify(sources), time, sources);
        summary.OnDeserialized();
        return summary;
    }

    private static ObservationOutcome Classify(IReadOnlyList<ObservationSource> sources)
    {
        if (sources.All(s => s.Status == ObservationSourceStatus.Succeeded && s.Issues.Count == 0))
            return ObservationOutcome.Complete;
        if (sources.Any(s => s.Status == ObservationSourceStatus.Succeeded))
            return ObservationOutcome.Partial;
        return sources.Any(s => s.Status == ObservationSourceStatus.Failed)
            ? ObservationOutcome.Unavailable : ObservationOutcome.Unsupported;
    }

    public void OnDeserialized()
    {
        ObservationGuard.Require(ObservedAtUtc != default && ObservedAtUtc.Offset == TimeSpan.Zero
            && Sources is { Count: > 0 } && Sources.All(s => s is not null)
            && Sources.DistinctBy(s => s.SourceId).Count() == Sources.Count);
        foreach (var source in Sources) source.OnDeserialized();
        ObservationGuard.Require(Outcome == Classify(Sources));
    }
}

public sealed record ActionDecision(
    [property: JsonRequired] string Action,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ActionAvailability>))]
    ActionAvailability Availability,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ReasonCode) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(ObservationGuard.Identifier(Action)
        && Enum.IsDefined(Availability)
        && (Availability == ActionAvailability.Allowed ? ReasonCode is null : ObservationGuard.Identifier(ReasonCode)));
}

public sealed record ObservedResource<T>(
    [property: JsonRequired] string ProviderId,
    [property: JsonRequired] string ResourceKey,
    [property: JsonRequired] string Origin,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    [property: JsonRequired] T Value,
    [property: JsonRequired] IReadOnlyList<ActionDecision> Actions) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(ObservationGuard.Identifier(ProviderId)
        && !string.IsNullOrWhiteSpace(ResourceKey) && ObservationGuard.Identifier(Origin)
        && (Revision is null || !string.IsNullOrWhiteSpace(Revision)) && Value is not null
        && Actions is not null && Actions.All(a => a is not null)
        && Actions.DistinctBy(a => a.Action).Count() == Actions.Count);
}

public sealed record Observation<T>(
    [property: JsonRequired] ObservationSummary Summary,
    [property: JsonRequired] IReadOnlyList<T> Items) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(Summary is not null && Items is not null
        && Items.All(item => item is not null)
        && (Items.Count == 0 || Summary.Outcome is ObservationOutcome.Complete or ObservationOutcome.Partial));
}
