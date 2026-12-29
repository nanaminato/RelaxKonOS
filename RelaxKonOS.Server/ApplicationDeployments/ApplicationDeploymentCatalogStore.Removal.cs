using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentCatalogStore
{
    private sealed record Removal(CatalogRemovalReceipt Receipt, Guid User, Guid Workspace, string[] RetiredKeys);

    private bool ValidRemovals()
    {
        if (_ledger.Removals is not { } records) return true;
        var keys = new HashSet<string>(_ledger.Receipts.Select(r => r.Write.KeyReference), StringComparer.Ordinal);
        return records.Length > 0 && records.All(r => r is { Receipt: not null, RetiredKeys: not null }
            && BrowserApiRoutes.IsRemovalPlanId(r.Receipt.PlanId) && r.Receipt.ApplicationId != Guid.Empty
            && r.Receipt.CommittedAt != default && r.User != Guid.Empty && r.Workspace != Guid.Empty
            && r.RetiredKeys.All(key => ApplicationDeploymentValidation.IsValidReference(key, 64) && keys.Add(key)))
            && records.Select(r => r.Receipt.PlanId).Distinct().Count() == records.Length
            && records.Select(r => r.Receipt.ApplicationId).Distinct().Count() == records.Length
            && !records.Select(r => r.Receipt.ApplicationId).Intersect(_ledger.Applications.Select(a => a.Id)
                .Concat(_ledger.Receipts.Select(r => r.Application.Id))).Any();
    }

    internal CatalogRemovalReceipt? RemovalReceipt(Guid id, string plan, BusinessRemovalScope scope)
    {
        lock (_gate)
        {
            EnsureAvailable();
            return _ledger.Removals?.SingleOrDefault(r => r.Receipt.ApplicationId == id && r.Receipt.PlanId == plan
                && r.User == scope.UserId && r.Workspace == scope.WorkspaceId)?.Receipt;
        }
    }

    internal string RemovalStamp(Guid id)
    {
        if (!Monitor.IsEntered(_gate)) throw new InvalidOperationException();
        var files = new PinnedDirectoryReader([Path.GetDirectoryName(_path)!]);
        if (_fileStamp is null || files.Digest(_path, _fileStamp) != Stamp(_ledger))
            throw new InvalidDataException();
        return ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(new
        {
            Application = _ledger.Applications.Single(a => a.Id == id),
            Revisions = ReadRevisions(id),
            Volumes = _ledger.Volumes?.Where(v => v.Binding.ApplicationId == id),
            Receipts = _ledger.Receipts.Where(r => r.Application.Id == id)
        }, Json));
    }

    internal void CommitRemoval(CatalogRemovalReceipt receipt, BusinessRemovalScope scope,
        ApplicationDeploymentSecretStore secrets)
    {
        if (!Monitor.IsEntered(_gate)) throw new InvalidOperationException();
        CommitChange(WithoutInstance(_ledger, receipt, scope), secrets);
    }

    private static Ledger WithoutInstance(Ledger current, CatalogRemovalReceipt receipt, BusinessRemovalScope scope)
    {
        var id = receipt.ApplicationId;
        var retired = current.Receipts.Where(r => r.Application.Id == id).Select(r => r.Write.KeyReference).ToArray();
        return current with
        {
            Applications = [.. current.Applications.Where(a => a.Id != id)],
            Revisions = [.. current.Revisions.Where(r => r.ApplicationId != id)],
            Receipts = [.. current.Receipts.Where(r => r.Application.Id != id)],
            Removals = [.. current.Removals ?? [], new Removal(receipt, scope.UserId, scope.WorkspaceId, retired)]
        };
    }
}

internal sealed partial class ApplicationDeploymentSecretStore
{
    internal (int Count, string Stamp) InspectRetained(Guid id)
    {
        if (!Monitor.IsEntered(_gate)) throw new InvalidOperationException();
        CheckFiles(id, remove: false);
        // An input still materialized on disk needs separate reconciliation before retirement.
        var directory = Path.Combine(_root, "mounts", id.ToString("N"));
        if (Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidDataException();
        var versions = _ledger.Entries.Where(e => e.ApplicationId == id).ToArray();
        return (versions.Length, Hash(JsonSerializer.SerializeToUtf8Bytes(versions, Json)));
    }

    internal void CommitRetainedRemoval(CatalogRemovalReceipt receipt, BusinessRemovalScope scope)
    {
        if (!Monitor.IsEntered(_gate) || !ReferenceEquals(_draft, _ledger)) throw new InvalidOperationException();
        var retained = _ledger.Entries.Where(e => e.ApplicationId != receipt.ApplicationId).ToArray();
        if (retained.Length != _ledger.Entries.Length) _draft = new Ledger(retained);
        _catalog.CommitRemoval(receipt, scope, this);
    }
}
