using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Certificate;

/// <summary>Durable scan boundaries; outcome counts are read from the operation ledger.</summary>
internal sealed partial class CertificateRenewalRunRepository(IHostEnvironment environment, bool offline = false)
{
    private const string Core = "certificate.core";
    private const string Offline = "certificate.offline";
    private readonly string _executor = offline ? Offline : Core;
    private static readonly System.Text.Json.JsonSerializerOptions Json = new() { AllowDuplicateProperties = false };
    private readonly string _path = Path.Combine(environment.ContentRootPath, "data", "certificate-renewal-runs.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private sealed record Run(Guid Id, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, Guid[] Operations, int Rejected,
        bool Scheduled = false, Guid[]? RejectedCertificates = null, string? ExecutorId = null)
    {
        internal Slot ToSlot() => new(Id, Operations, RejectedCertificates ?? []);
    }
    internal sealed record Slot(Guid Id, IReadOnlyList<Guid> Operations, IReadOnlyList<Guid> RejectedCertificates)
    {
        internal string RequestKey => $"background-scan-{Id:N}";
    }

    internal async Task<DateTimeOffset?> NextScanAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return Read().LastOrDefault(run => run.Scheduled)?.CompletedAt?.AddDays(1); }
        finally { _gate.Release(); }
    }

    internal async Task<Slot?> BeginDueAsync(DateTimeOffset now, CertificateOperationStore operations, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var runs = Read(out var stamp);
            var latest = runs.LastOrDefault();
            if (latest?.CompletedAt?.AddDays(1) > now) return null;
            var target = latest is { CompletedAt: null }
                ? latest with { ExecutorId = _executor }
                : new Run(Guid.NewGuid(), now, null, [], 0, Scheduled: true, ExecutorId: _executor);
            if (latest?.Id == target.Id && latest.ExecutorId == _executor) return latest.ToSlot();

            var admission = new ScanAdmission(this, runs, latest, target, stamp, operations, ct);
            await admission.ClaimAsync();
            return target.ToSlot();
        }
        finally { _gate.Release(); }
    }

    internal Task AttachAsync(Guid id, IReadOnlyCollection<Guid> operationIds, CancellationToken ct) => UpdateAsync(id, runs =>
    {
        var index = runs.FindIndex(r => r.Id == id);
        var run = runs[index];
        runs[index] = run with { Operations = run.Operations.Concat(operationIds).Distinct().ToArray() };
    }, ct);

    public Task AddAsync(Guid id, Guid certificateId, Guid operationId, CancellationToken ct) => UpdateAsync(id, runs =>
    {
        var index = runs.FindIndex(r => r.Id == id);
        var run = runs[index];
        runs[index] = operationId == Guid.Empty ? run with { RejectedCertificates = (run.RejectedCertificates ?? []).Append(certificateId).Distinct().ToArray() }
            : run with { Operations = run.Operations.Append(operationId).Distinct().ToArray() };
    }, ct);
    public Task EndAsync(Guid id, DateTimeOffset now, CancellationToken ct) => UpdateAsync(id, runs =>
    {
        var index = runs.FindIndex(r => r.Id == id);
        runs[index] = runs[index] with { CompletedAt = now };
    }, ct);

    public async Task<IReadOnlyList<CertificateRenewalRunDto>> ListAsync(CertificateOperationStore operations, CancellationToken ct)
    {
        List<Run> runs;
        await _gate.WaitAsync(ct);
        try { runs = Read(); }
        finally { _gate.Release(); }
        var result = new List<CertificateRenewalRunDto>(await operations.GetManualRenewalRunsAsync(ct));
        foreach (var run in runs)
        {
            var outcomes = new List<CertificateOperationDto>();
            foreach (var id in run.Operations)
            {
                var operation = await operations.GetAsync(id, ct);
                if (operation is not { Kind: "renew" }) throw new InvalidDataException("Missing renewal receipt for scan.");
                outcomes.Add(operation);
            }
            var pending = outcomes.Count(o => o.State is CertificateOperationState.Queued or CertificateOperationState.Running);
            result.Add(new CertificateRenewalRunDto(run.Id, run.StartedAt, pending == 0 && run.CompletedAt is { } end ? outcomes.Select(o => o.CompletedAt ?? end).Append(end).Max() : null, true,
                outcomes.Count(o => o.State == CertificateOperationState.Succeeded),
                run.Rejected + (run.RejectedCertificates?.Length ?? 0) + outcomes.Count(o => o.State == CertificateOperationState.Failed), pending,
                outcomes.Count(o => o.State == CertificateOperationState.Cancelled)));
        }
        return result.OrderByDescending(r => r.StartedAt).ToArray();
    }
    private List<Run> Read() => Read(out _);
    private List<Run> Read(out string? stamp) =>
        Validate(PinnedJsonLedger.Read<List<Run>>(_path, Json, out stamp, allowDataLink: true) ?? []);

    internal static bool SettledForPurge(string path, IReadOnlySet<Guid> renewals, out string? stamp)
    {
        var runs = Validate(PinnedJsonLedger.Read<List<Run>>(path, Json, out stamp) ?? []);
        return runs.All(run => run.CompletedAt != null && run.Operations.All(renewals.Contains));
    }

    private static List<Run> Validate(List<Run> runs)
    {
        var ids = new HashSet<Guid>();
        var pending = false;
        var attributed = false;
        foreach (var run in runs)
        {
            if (pending || run == null || run.Id == Guid.Empty || !ids.Add(run.Id) || !run.Scheduled ||
                run.ExecutorId is not (null or Core or Offline) || attributed && run.ExecutorId == null ||
                run.StartedAt == default || run.Operations == null || !Unique(run.Operations) ||
                run.Rejected < 0 || !Unique(run.RejectedCertificates ?? []))
                throw new InvalidDataException("Ambiguous certificate scan history.");
            attributed |= run.ExecutorId != null;
            pending = run.CompletedAt == null;
        }
        return runs;

        static bool Unique(Guid[] values) => !values.Contains(Guid.Empty) && values.Distinct().Count() == values.Length;
    }

    private async Task UpdateAsync(Guid id, Action<List<Run>> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var runs = Read(out var stamp);
            if (runs.LastOrDefault() is not { CompletedAt: null } latest || latest.Id != id || latest.ExecutorId != _executor)
                throw new InvalidDataException("Renewal scan is no longer owned by this executor.");
            update(runs);
            await SaveAsync(runs, stamp, ct);
        }
        finally { _gate.Release(); }
    }

    private Task<string> SaveAsync(List<Run> runs, string? expected, CancellationToken ct) =>
        PinnedJsonLedger.SaveCheckedAsync(_path, Validate(runs), Json, expected, ct, allowDataLink: true);
}
