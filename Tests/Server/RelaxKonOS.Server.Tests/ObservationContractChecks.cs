using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Observations;

internal static class ObservationContractChecks
{
    public static void Run()
    {
        var time = DateTimeOffset.UnixEpoch;
        var json = RelaxKonOsJsonOptions.Default;
        SourceResult<string> ok = new(new("service", ObservationSourceStatus.Succeeded, []), []);
        SourceResult<string> failed = new(new("configuration", ObservationSourceStatus.Failed,
            [new("configuration", "observation.timeout", true)]), []);
        SourceResult<string> unsupported = new(new("platform", ObservationSourceStatus.Unsupported,
            [new("platform", "observation.unsupported", false)]), []);
        Observation<string> Combine(string[] plan, params SourceResult<string>[] results) =>
            ObservationAggregator.Combine(plan, results, time, value => value.Split(':')[0]);

        Check(Combine(["service"], ok) is { Summary.Outcome: ObservationOutcome.Complete, Items.Count: 0 });
        var partial = Combine(["service", "configuration"], failed, ok);
        Check(partial is { Summary.Outcome: ObservationOutcome.Partial, Items.Count: 0 });
        var wire = JsonSerializer.Serialize(partial, json);
        Check(wire == JsonSerializer.Serialize(Combine(["service", "configuration"], ok, failed), json));
        Check(JsonSerializer.Deserialize<Observation<string>>(wire, json)!.Summary.Sources[0].SourceId == "service");
        Check(Combine(["platform"], unsupported).Summary.Outcome == ObservationOutcome.Unsupported);
        Check(Combine(["configuration", "platform"], failed, unsupported).Summary.Outcome == ObservationOutcome.Unavailable);

        var conflict = Combine(["service"], ok with { Items = ["a:1", "a:2", "b:1", "b:1", "a:1"] });
        Check(conflict.Items.SequenceEqual(["b:1"]) && conflict.Summary.Outcome == ObservationOutcome.Partial);
        Reject<InvalidOperationException>(() => Combine([]));
        Reject<InvalidOperationException>(() => Combine(["service"], failed));
        Reject<InvalidOperationException>(() => Combine(["configuration"], failed with { Items = ["unexpected"] }));
        Reject<InvalidOperationException>(() => Combine(["service", "service"], ok, ok));

        foreach (var broken in new[] {
            wire.Replace("\"partial\"", "1"), wire.Replace("partial", "complete"),
            wire.Replace("partial", "unexpected"), wire.Replace("\"failed\"", "2"),
            wire.Replace("configuration", "service"), wire.Replace("retryable", "missing"),
            wire.Replace("items", "missing"), wire.Replace("issues", "missing"),
            wire.Replace("1970-01-01T00:00:00+00:00", "1970-01-01T00:00:00+01:00") })
            Reject<JsonException>(() => JsonSerializer.Deserialize<Observation<string>>(broken, json));

        Check(ActionDecisionEvaluator.Evaluate("install", false, false, true, "private.detail")
            is { Availability: ActionAvailability.Denied, ReasonCode: "observation.denied" });
        Check(ActionDecisionEvaluator.Evaluate("install", true, false, true).Availability == ActionAvailability.Unknown);
        Check(ActionDecisionEvaluator.Evaluate("install", true, true, true).Availability == ActionAvailability.RequiresConfirmation);
        var allowed = ActionDecisionEvaluator.Evaluate("read", true, true, false);
        var action = JsonSerializer.Serialize(allowed, json);
        Check(JsonSerializer.Deserialize<ActionDecision>(action, json) == allowed);
        Reject<JsonException>(() => JsonSerializer.Deserialize<ActionDecision>(action.Replace("reasonCode", "missing"), json));
        Reject<JsonException>(() => JsonSerializer.Deserialize<ActionDecision>(action.Replace("allowed", "denied"), json));
        Console.WriteLine("Observation contracts, aggregation and action checks passed.");
    }

    private static void Check(bool value)
    {
        if (!value) throw new InvalidOperationException("Unexpected observation result.");
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
