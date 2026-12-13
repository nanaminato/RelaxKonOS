using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia.Threading;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Services.Developer;

internal sealed record PackageCatalogResult(long Generation, ObservationSummary Observation,
    bool Published, bool CacheSaved)
{
    public bool Complete => Published && Observation.Outcome == ObservationOutcome.Complete;
}

public sealed partial class DeveloperPackageManager
{
    private readonly Dictionary<string, PackageCandidate> _observedPackages = new(StringComparer.Ordinal);

    internal async Task<PackageCatalogResult> RefreshInstalledAsync(CancellationToken ct = default)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            var scan = await Scanner.ScanAsync(ct);
            foreach (var issue in scan.Issues)
                RecordActivationDiagnostic($"VSD package discovery: app={issue.AppId ?? "<unknown>"}, code={issue.Code}.");

            // Re-read fixed pointers and selected metadata under the same installation gate.
            // A scan made before a manual refresh cannot publish over a newer observation.
            var current = scan.Summary.Outcome == ObservationOutcome.Unavailable ? scan : await Scanner.ScanAsync(ct);
            var unavailable = current.Summary.Outcome == ObservationOutcome.Unavailable;
            var changed = !scan.Issues.SequenceEqual(current.Issues)
                || !scan.Candidates.SequenceEqual(current.Candidates, CandidateComparer.Instance);
            ct.ThrowIfCancellationRequested();
            return await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (current.Generation != Volatile.Read(ref _scanGeneration) ||
                    (!unavailable && current.Generation != scan.Generation + 1))
                    return new PackageCatalogResult(current.Generation, Incomplete(current.Summary, "vsd.package.scan.superseded"), false, false);
                if (unavailable || changed)
                {
                    _catalogComplete = false;
                    BlockUnconfirmedAdapters([]);
                    if (unavailable)
                        return new PackageCatalogResult(current.Generation, current.Summary, false, false);
                    RecordActivationDiagnostic("VSD package discovery: code=vsd.package.scan.superseded.");
                    return new PackageCatalogResult(current.Generation, Incomplete(current.Summary, "vsd.package.scan.superseded"), false, false);
                }
                return PublishCatalog(current);
            });
        }
        finally { _mutations.Release(); }
    }

    private PackageCatalogResult PublishCatalog(PackageScanResult scan)
    {
        var next = new ConcurrentDictionary<string, DeveloperAppRecord>(StringComparer.Ordinal);
        var summary = scan.Summary;
        foreach (var candidate in scan.Candidates)
        {
            var record = candidate.Record;
            var id = new AppId(record.Id);
            try
            {
                var existing = _applications.Get(id);
                if (existing is ExternalApplicationAdapter adapter)
                {
                    // A refresh never closes windows, unloads a running package or upgrades it.
                    var prior = adapter.InstalledRecord;
                    if (prior.VerifiedDigest != record.VerifiedDigest || !CandidateComparer.SameMetadata(prior, record) ||
                        (_observedPackages.TryGetValue(record.Id, out var previous) &&
                            ReferenceEquals(previous.Record, prior) && !CandidateComparer.Instance.Equals(previous, candidate)))
                    {
                        adapter.DiscoveryBlocked = true;
                        throw new InvalidOperationException("Package identity changed.");
                    }
                    record = prior;
                    adapter.DiscoveryBlocked = false;
                }
                else if (existing is not null)
                    throw new InvalidOperationException("Application already registered.");
                else if (!record.IsDesktopShell)
                    _applications.Register(CreateAdapter(record));

                _observedPackages[record.Id] = candidate with { Record = record };
                next[record.Id] = record;
            }
            catch (Exception error)
            {
                summary = Incomplete(summary, "vsd.package.registration.failed");
                RecordActivationDiagnostic($"VSD package registration: app={record.Id}, error={error.GetType().Name}.");
            }
        }
        BlockUnconfirmedAdapters(next.Keys);
        _catalog = next;
        _catalogComplete = summary.Outcome == ObservationOutcome.Complete;
        var cacheSaved = _catalogComplete && SaveCatalog(_catalogPath, next);
        PublishPackagesChanged();
        return new(scan.Generation, summary, true, cacheSaved);
    }

    private void BlockUnconfirmedAdapters(IEnumerable<string> confirmed)
    {
        foreach (var id in _catalog.Keys.Except(confirmed, StringComparer.Ordinal))
            if (_applications.Get(new AppId(id)) is ExternalApplicationAdapter adapter)
                adapter.DiscoveryBlocked = true;
    }

    private static ObservationSummary Incomplete(ObservationSummary summary, string code)
    {
        var source = summary.Sources.Single();
        return ObservationSummary.Create(summary.ObservedAtUtc,
            [source with { Issues = [.. source.Issues, new ObservationIssue(source.SourceId, code, true)] }]);
    }

    private sealed class CandidateComparer : IEqualityComparer<PackageCandidate>
    {
        internal static readonly CandidateComparer Instance = new();
        internal static bool SameMetadata(DeveloperAppRecord x, DeveloperAppRecord y) =>
            JsonSerializer.Serialize(x) == JsonSerializer.Serialize(y);
        public bool Equals(PackageCandidate? x, PackageCandidate? y) => x is not null && y is not null
            && x.PointerHash == y.PointerHash && x.EntryHash == y.EntryHash
            && x.Record.VerifiedDigest == y.Record.VerifiedDigest && SameMetadata(x.Record, y.Record);
        public int GetHashCode(PackageCandidate candidate) => HashCode.Combine(candidate.PointerHash, candidate.EntryHash);
    }
}
