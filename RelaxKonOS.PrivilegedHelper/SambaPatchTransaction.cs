using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// The replacement boundary must verify current() immediately before switching, preserve
// metadata and return the identity of the staged inode, not an arbitrary subsequent read.
internal interface ISambaPatchHost
{
    Task<SambaSourceGraph?> CaptureAsync(SambaServiceEntry expected, CancellationToken ct);
    Task<bool> ValidateAsync(SambaSourceGraph view, CancellationToken ct);
    Task<SambaInput?> ReplaceAsync(SambaExpansion target, ReadOnlyMemory<byte> bytes,
        Func<Task<bool>> current, CancellationToken ct);
    Task<bool> ValidateLiveAsync(SambaServiceEntry expected);
    Task<bool> ReloadAsync(SambaServiceEntry expected);
    Task<bool> HealthyAsync(SambaServiceEntry expected);
}

internal sealed class SambaPatchTransaction(ISambaPatchHost host, Func<bool> authorized)
{
    // A rename changes both inode and ctime. Bind the actual post-switch identity only after
    // validation, reload (if necessary) and the final comparison against this transaction's file.
    internal string? PublishedRevision { get; private set; }

    internal async Task<SambaPatchOutcome> ApplyAsync(SambaCandidateTree plan, CancellationToken ct)
    {
        PublishedRevision = null;
        var entry = plan.Service;
        var index = plan.Patch.Expansion;
        var before = plan.Original;
        var after = plan.Candidate;
        var active = false;
        var committed = false;
        try
        {
            if (before.Revision() != plan.Patch.GraphRevision || !await Matches(before, ct))
                return SambaPatchOutcome.Conflict;
            if (!await host.ValidateAsync(after, ct)) return SambaPatchOutcome.Rejected;
            ct.ThrowIfCancellationRequested();
            if (!await Matches(before, ct)) return SambaPatchOutcome.Conflict;
            active = true;
            var written = await host.ReplaceAsync(before.Files[index], after.Files[index].Document.Original,
                async () => await Matches(before, ct) && authorized(), ct);
            if (written == null) return SambaPatchOutcome.Conflict;
            committed = true;

            // From the first successful switch onward a client disconnect cannot stop recovery.
            var published = Rebind(after, written);
            if (published == null || !await Matches(published, CancellationToken.None))
                return SambaPatchOutcome.ReconciliationRequired;
            var result = await Verify(published);
            if (result == SambaMainConfiguration.Publication.ConfigurationOnly) return SambaPatchOutcome.ConfigurationOnly;
            if (result == SambaMainConfiguration.Publication.Reloaded) return SambaPatchOutcome.Reloaded;
            if (result == SambaMainConfiguration.Publication.Changed ||
                !await Matches(published, CancellationToken.None) ||
                !await host.ValidateAsync(before, CancellationToken.None) ||
                !await Matches(published, CancellationToken.None))
                return SambaPatchOutcome.ReconciliationRequired;
            var restored = await host.ReplaceAsync(published.Files[index], before.Files[index].Document.Original,
                () => Matches(published, CancellationToken.None), CancellationToken.None);
            if (restored == null || Rebind(before, restored) is not { } rollback ||
                !await Matches(rollback, CancellationToken.None)) return SambaPatchOutcome.ReconciliationRequired;
            return await Verify(rollback) is SambaMainConfiguration.Publication.ConfigurationOnly
                or SambaMainConfiguration.Publication.Reloaded
                ? SambaPatchOutcome.Compensated : SambaPatchOutcome.ReconciliationRequired;
        }
        catch (OperationCanceledException) when (!committed && ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return active ? SambaPatchOutcome.ReconciliationRequired : SambaPatchOutcome.Rejected;
        }

        async Task<bool> Matches(SambaSourceGraph expected, CancellationToken token)
        {
            var live = await host.CaptureAsync(entry, token);
            return live != null && live.Gaps.Count == 0 && live.Revision() == expected.Revision();
        }

        SambaSourceGraph? Rebind(SambaSourceGraph graph, SambaInput actual)
        {
            var files = graph.Files.ToArray();
            if (string.IsNullOrWhiteSpace(actual.Identity) || string.IsNullOrWhiteSpace(actual.Revision) ||
                !actual.Bytes.Span.SequenceEqual(files[index].Document.Original.Span)) return null;
            files[index] = files[index] with { Input = actual };
            return graph with { Files = files };
        }

        async Task<SambaMainConfiguration.Publication> Verify(SambaSourceGraph expected)
        {
            if (!await host.ValidateLiveAsync(entry)) return SambaMainConfiguration.Publication.Failed;
            var verified = await SambaMainConfiguration.VerifyAsync(entry, () => Matches(expected, CancellationToken.None),
                () => host.ReloadAsync(entry), () => host.HealthyAsync(entry));
            if (verified is SambaMainConfiguration.Publication.ConfigurationOnly or SambaMainConfiguration.Publication.Reloaded)
            {
                if (!await Matches(expected, CancellationToken.None)) return SambaMainConfiguration.Publication.Changed;
                PublishedRevision = SambaNativeObservation.Revision(expected, entry);
            }
            return verified;
        }
    }
}
