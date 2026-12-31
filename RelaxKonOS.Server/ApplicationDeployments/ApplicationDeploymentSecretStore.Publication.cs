using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentSecretStore
{
    private readonly IDataProtector _publication;
    private Ledger? _draft;

    // Lock order is secret store, then catalog. The catalog invokes Publish only under both locks.
    // No partially edited version becomes visible while validating the rest of a request.
    internal ApplicationRecord WithDefinition(Func<ApplicationRecord> change)
    {
        lock (_gate)
        {
            if (_draft is not null) throw new InvalidOperationException("Nested definition write.");
            _draft = _ledger;
            try { return change(); }
            finally { _draft = null; }
        }
    }

    internal bool HasChanges => _draft is not null && _draft != _ledger;

    private sealed record Publication(Guid Id, string Root, string? Before, string After, string Catalog, bool Published, Guid? Retirement = null,
        string? RetirementContext = null, string? RetirementFile = null);

    private string Seal(Publication plan) => _publication.Protect(JsonSerializer.Serialize(plan, Json));

    internal void Publish(string beforeCatalog, string afterCatalog, Action<string> prepare, Action<string> publish)
    {
        if (!Monitor.IsEntered(_gate) || _draft is null || !HasChanges) throw new InvalidOperationException();
        EnsureAvailable();
        try
        {
            Directory.CreateDirectory(_root);
            var files = new PinnedDirectoryReader([_root]);
            var before = Digest(files, _path);
            if (before is null ? _ledger.Entries.Length != 0 : before != Hash(JsonSerializer.SerializeToUtf8Bytes(_ledger, Json)))
                throw new InvalidDataException();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(_draft, Json);
            var plan = new Publication(Guid.NewGuid(), files.IdentifyDirectory(_root), before, Hash(bytes), beforeCatalog, false);
            var stage = Stage(plan);
            prepare(Seal(plan));
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            if (Digest(files, stage) != plan.After || Digest(files, _path) != plan.Before) throw new InvalidDataException();
            plan = plan with { Catalog = afterCatalog, Published = true };
            publish(Seal(plan));
            Resolve(files, plan);
            _ledger = _draft;
        }
        catch
        {
            _unavailable = true;
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
        }
    }

    internal void RecoverPublication(string ticket, string catalogRoot, Func<Guid?, string> catalog)
    {
        var plan = JsonSerializer.Deserialize<Publication>(_publication.Unprotect(ticket), Json);
        if (plan is null || plan.Id == Guid.Empty || plan.Catalog != catalog(plan.Retirement)
            || !ApplicationDeploymentValidation.IsValidReference(plan.After, 64)
            || plan.Before != null && !ApplicationDeploymentValidation.IsValidReference(plan.Before, 64))
            throw new InvalidDataException();
        if (plan.Retirement != null) FinishRetirement(new(catalogRoot, _root), plan);
        else Resolve(new PinnedDirectoryReader([_root]), plan);
    }

    // Reconcile both sides of the rename. Never infer rollback from a missing catalog or
    // remove an unrecognized file, even when its name looks like one of our stages.
    private void Resolve(PinnedDirectoryReader files, Publication plan)
    {
        if (files.IdentifyDirectory(_root) != plan.Root) throw new InvalidDataException();
        var stage = Stage(plan);
        var pending = Digest(files, stage);
        var active = Digest(files, _path);
        if (pending is not null && pending != plan.After) throw new InvalidDataException();
        if (!plan.Published)
        {
            if (active != plan.Before) throw new InvalidDataException();
            if (pending is not null) File.Delete(stage);
            return;
        }
        if (pending is not null)
        {
            if (active != plan.Before) throw new InvalidDataException();
            File.Move(stage, _path, overwrite: active is not null);
        }
        if (Digest(files, _path) != plan.After) throw new InvalidDataException();
    }

    private string Stage(Publication plan) => Path.Combine(_root, $"secrets.{plan.Id:N}.stage");

    private static string? Digest(PinnedDirectoryReader files, string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        return files.Digest(path, files.Identify(path));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
