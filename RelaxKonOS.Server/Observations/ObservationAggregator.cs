using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Server.Observations;

internal sealed record SourceResult<T>(ObservationSource Source, IReadOnlyList<T> Items);

internal static class ObservationAggregator
{
    // The plan has already been filtered by the caller's authorized scope.
    internal static Observation<T> Combine<T, TKey>(
        IReadOnlyList<string> plan, IReadOnlyList<SourceResult<T>> results,
        DateTimeOffset observedAtUtc, Func<T, TKey> nativeKey, IEqualityComparer<T>? facts = null)
        where TKey : notnull
    {
        if (plan.Count == 0 || plan.Count != results.Count || plan.Distinct().Count() != plan.Count)
            throw new InvalidOperationException("Invalid observation plan.");

        var bySource = results.ToDictionary(r => r.Source.SourceId, StringComparer.Ordinal);
        var sources = new List<ObservationSource>();
        var entries = new List<(TKey Key, T Item)>();
        var positions = new Dictionary<TKey, int>();
        var conflicts = new HashSet<TKey>();
        facts ??= EqualityComparer<T>.Default;

        foreach (var id in plan)
        {
            if (!bySource.TryGetValue(id, out var result))
                throw new InvalidOperationException("Missing observation source.");
            var source = result.Source;
            source.OnDeserialized();
            if (source.Status != ObservationSourceStatus.Succeeded && result.Items.Count != 0)
                throw new InvalidOperationException("A failed source returned resources.");

            var ambiguous = false;
            foreach (var item in result.Items)
            {
                ArgumentNullException.ThrowIfNull(item);
                var key = nativeKey(item);
                if (positions.TryAdd(key, entries.Count))
                    entries.Add((key, item));
                else if (!facts.Equals(entries[positions[key]].Item, item))
                {
                    conflicts.Add(key);
                    ambiguous = true;
                }
            }
            if (ambiguous)
                source = source with { Issues = [.. source.Issues, new(id, "observation.identityConflict", false)] };
            sources.Add(source);
        }

        return new(ObservationSummary.Create(observedAtUtc, sources.ToArray()),
            entries.Where(e => !conflicts.Contains(e.Key)).Select(e => e.Item).ToArray());
    }
}

internal static class ActionDecisionEvaluator
{
    public static ActionDecision Evaluate(string action, bool? authorized, bool evidenceComplete,
        bool requiresConfirmation, string? deniedReason = null)
    {
        var decision = authorized switch
        {
            false => new ActionDecision(action, ActionAvailability.Denied, "observation.denied"),
            null => new(action, ActionAvailability.Unknown, "observation.insufficientEvidence"),
            _ when deniedReason is not null => new(action, ActionAvailability.Denied, deniedReason),
            _ when !evidenceComplete => new(action, ActionAvailability.Unknown, "observation.insufficientEvidence"),
            _ when requiresConfirmation => new(action, ActionAvailability.RequiresConfirmation, "observation.confirmationRequired"),
            _ => new(action, ActionAvailability.Allowed, null)
        };
        decision.OnDeserialized();
        return decision;
    }
}
