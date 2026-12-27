using System.Globalization;
using System.Text;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.PrivilegedHelper;

// This is only a byte candidate. Native validation and a locked reread are still required before publication.
internal sealed record SquidListenerPatch(string Instance, string BaseRevision, int Order, int PreviousPort,
    int DesiredPort, int Offset, byte[] Candidate)
{
    public override string ToString() => $"Squid listener {PreviousPort} -> {DesiredPort}";

    private sealed class Frozen(SquidNativeGraph graph, string entry, SquidSourceFile? replacement) : ISquidSource
    {
        public Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!graph.Sources.TryGetValue(path, out var original)) throw new FileNotFoundException();
            return Task.FromResult(path == entry && replacement != null ? replacement : original);
        }

        public Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!graph.Expansions.TryGetValue(pattern, out var names)) throw new IOException();
            return Task.FromResult<IReadOnlyList<string>>(names);
        }
    }

    internal static (int Order, int Port, int Offset)? Locate(SquidNativeGraph original, SquidDirectiveProjection view, string? entry)
    {
        if (entry == null || original.Revision == null || view.Gaps.Count != 0 ||
            view.Items.Where(i => i.Kind == SquidDirectiveKind.Listener).ToArray() is not
                [{ Category: "http_port", Port: int oldPort, Order: int order }] || oldPort < 1024) return null;
        var target = original.Declarations[order - 1];
        if (target.Path != entry || target.Continued || target.ArgumentOffset < 0 || target.Arguments is not [var literal])
            return null;
        var source = original.Sources[entry];
        if (original.Sources.Values.Count(f => f.Identity == source.Identity) != 1) return null;
        var digits = oldPort.ToString(CultureInfo.InvariantCulture);
        var offset = target.ArgumentOffset + literal.Length - digits.Length;
        var end = offset + digits.Length;
        var bytes = source.Bytes;
        if (end > bytes.Length || end > target.Start + target.Length ||
            !bytes.AsSpan(offset, digits.Length).SequenceEqual(Encoding.ASCII.GetBytes(digits)) ||
            end < bytes.Length && bytes[end] is not (9 or 10 or 13 or 32)) return null;
        return (order, oldPort, offset);
    }

    // Rebuild the reviewed graph from the protected entry and the live include
    // files. This verifies the original revision, including file identities and
    // wildcard expansions, even after an atomic replacement of the entry.
    internal static async Task<SquidListenerPatch?> ReconstructAsync(SquidObservation live,
        SquidListenerJournal.Image image, CancellationToken ct)
    {
        if (live.Problem != null || live.Instance != image.Instance ||
            live.Instance.Entry is not { } entry || live.Graph is not { Revision: not null } graph ||
            !graph.Sources.ContainsKey(entry)) return null;
        var before = await SquidNativeGraph.ObserveAsync(new Frozen(graph, entry, image.Original), entry, ct);
        var check = image.Intent.Check;
        return await PrepareAsync(live with { Graph = before }, check.Instance, check.Revision, check.Order, check.DesiredPort, ct);
    }

    internal static async Task<SquidListenerPatch?> PrepareAsync(SquidObservation observed, string expectedInstance,
        string expectedRevision, int order, int desiredPort, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (observed.Problem != null || observed.Instance is not { Entry: { } entry, Identity: { } instance,
                State: SquidServiceState.Running or SquidServiceState.Stopped } ||
            instance != expectedInstance || observed.Graph is not { Revision: { } revision } graph ||
            revision != expectedRevision || desiredPort is < 1024 or > 65535 || order < 1 ||
            order > graph.Declarations.Count || graph.Declarations.Count > 2048) return null;

        // Rebuild from the captured bytes and expansion sets. Never trust a display ordinal as an offset.
        var original = await SquidNativeGraph.ObserveAsync(new Frozen(graph, entry, null), entry, ct);
        if (original.Revision != revision) return null;
        var view = SquidDirectiveProjection.Create(original);
        if (Locate(original, view, entry) is not { } located || located.Order != order || located.Port == desiredPort)
            return null;
        var (_, oldPort, offset) = located;
        var literal = original.Declarations[order - 1].Arguments[0];
        var digits = oldPort.ToString(CultureInfo.InvariantCulture);
        var desired = desiredPort.ToString(CultureInfo.InvariantCulture);
        var end = offset + digits.Length;
        var bytes = original.Sources[entry].Bytes;
        var candidate = new byte[bytes.Length + desired.Length - digits.Length];
        bytes.AsSpan(0, offset).CopyTo(candidate);
        Encoding.ASCII.GetBytes(desired, candidate.AsSpan(offset));
        bytes.AsSpan(end).CopyTo(candidate.AsSpan(offset + desired.Length));

        var after = await SquidNativeGraph.ObserveAsync(new Frozen(original, entry, original.Sources[entry] with { Bytes = candidate }), entry, ct);
        if (after.Revision == null || after.Declarations.Count != original.Declarations.Count) return null;
        var next = literal[..^digits.Length] + desired;
        for (var index = 0; index < original.Declarations.Count; index++)
        {
            var before = original.Declarations[index];
            var actual = after.Declarations[index];
            if (before.Path != actual.Path || before.Name != actual.Name || before.Line != actual.Line ||
                before.Continued != actual.Continued ||
                !actual.Arguments.SequenceEqual(index == order - 1 ? [next] : before.Arguments)) return null;
        }
        if (SquidDirectiveProjection.Create(after).Items[order - 1].Port != desiredPort) return null;
        return new(instance, revision, order, oldPort, desiredPort, offset, candidate);
    }
}
