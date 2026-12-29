using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.ApplicationDeployments;

// No path, secret material or Docker endpoint is accepted from an uninstall caller.
// The two system installers can address only the default or a registered root below their own server data.
internal sealed record DeploymentUninstallSelection(string PlanId, Guid ApplicationId, DateTimeOffset ExpiresAt,
    string Engine, string RootDigest, string Snapshot, string? Ticket)
{
    internal const string Kind = "application-deployments.instances";
    internal string Revision => ApplicationDeploymentValidation.Reference(Engine + RootDigest + Snapshot);
    internal bool Valid => (OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) &&
        BrowserApiRoutes.IsRemovalPlanId(PlanId) && ApplicationId != Guid.Empty &&
        ApplicationDeploymentValidation.IsValidReference(Engine, 64) &&
        ApplicationDeploymentValidation.IsValidReference(RootDigest, 64) &&
        ApplicationDeploymentValidation.IsValidReference(Snapshot, 64) &&
        Ticket is null or { Length: > 0 and <= 2048 };

    internal bool Bind(RelaxKonOsDbContext db, string server, Action<string>? bind)
    {
        if (!Valid || DeploymentStorageRoots.ResolveForUninstall(server, db,
            ApplicationDeploymentOptions.DefaultDirectoryName, RootDigest) is not { } root) return false;
        var pinned = new PinnedDirectoryReader([server]);
        var stamp = pinned.IdentifyDirectory(root);
        if (!MatchesRoot(root) || pinned.IdentifyDirectory(root) != stamp) return false;
        bind?.Invoke(root);
        return true;
    }

    internal static string Fingerprint(string root, Guid id)
    {
        var files = new PinnedDirectoryReader([root]);
        var mounts = Path.Combine(root, "mounts", id.ToString("N"));
        try
        {
            _ = File.GetAttributes(mounts);
            files.IdentifyDirectory(mounts);
            if (Directory.EnumerateFileSystemEntries(mounts).Any()) throw new InvalidDataException();
        }
        catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException) { }

        string Describe(string name, bool optional = false)
        {
            var path = Path.Combine(root, name);
            if (optional)
            {
                try { _ = File.GetAttributes(path); }
                catch (FileNotFoundException) { return "-"; }
            }
            var stamp = files.Identify(path);
            return stamp + files.Digest(path, stamp);
        }
        return ApplicationDeploymentValidation.Reference(files.IdentifyDirectory(root) + Describe("catalog.json")
            + Describe("operations.json") + Describe("secrets.json", optional: true));
    }

    internal bool MatchesRoot(string root) => Valid && ApplicationDeploymentValidation.Reference(root) == RootDigest &&
        Fingerprint(root, ApplicationId) == Snapshot;
    internal bool VerifyEngine(string root, CancellationToken ct)
    {
        try
        {
            if (!MatchesRoot(root)) return false;
            var claims = ApplicationDeploymentCatalogStore.ReadUninstallClaims(root, ApplicationId);
            return Docker.LocalDockerInventoryReader.DetachedDeploymentAsync(ApplicationId, ct, claims)
                .GetAwaiter().GetResult() == Engine && MatchesRoot(root);
        }
        catch (Exception) { return false; }
    }

    public override string ToString() => nameof(DeploymentUninstallSelection);
}

internal sealed partial class ApplicationDeploymentCatalogStore
{
    // The clock at the irreversible write is unknown at approval time. Only that
    // one timestamp is excluded from the protected post-commit catalog digest.
    private static string RetirementStamp(Ledger settled, Guid id)
    {
        if (settled.Removals is not [.., var last] || last.Receipt.ApplicationId != id)
            throw new InvalidDataException();
        var records = settled.Removals.ToArray();
        records[^1] = last with { Receipt = last.Receipt with { CommittedAt = default } };
        return Stamp(settled with { Removals = records });
    }

    internal DeploymentUninstallSelection PrepareUninstall(CatalogRemovalReview review, BusinessRemovalScope scope,
        ApplicationDeploymentSecretStore secrets, ApplicationDeploymentOperationStore operations, string engine)
    {
        if (!Monitor.IsEntered(_gate)) throw new InvalidOperationException();
        var id = review.ApplicationId;
        var root = Path.GetDirectoryName(_path)!;
        var snapshot = DeploymentUninstallSelection.Fingerprint(root, id);
        operations.RequireSnapshot(root);
        _ = RemovalStamp(id);
        var next = WithoutInstance(_ledger, new(review.PlanId, id, default), scope);
        var ticket = secrets.PrepareRetirement(root, id, Stamp(next));
        if (snapshot != DeploymentUninstallSelection.Fingerprint(root, id)) throw new InvalidDataException();
        return new(review.PlanId, id, review.ExpiresAt, engine, ApplicationDeploymentValidation.Reference(root), snapshot, ticket);
    }

    // The sealed pre-stop snapshot includes the complete ledger, including all claim
    // proofs. Offline execution never needs to unlock secrets or accept names from the caller.
    internal static DeploymentVolumeBinding[]? ReadUninstallClaims(string root, Guid id)
    {
        var path = Path.Combine(root, "catalog.json");
        var current = PinnedJsonLedger.Read<Ledger>(path, Json, out var stamp);
        if (current is not { SecretPublication: null } || stamp == null ||
            new PinnedDirectoryReader([root]).Digest(path, stamp) != Stamp(current) ||
            current.Applications.SingleOrDefault(a => a.Id == id) is not
                { DesiredState: ApplicationDesiredState.Retained, CatalogTemplateId: not null } app) throw new InvalidDataException();
        if (!app.ManagedCompose) return null;
        if (app.ManagedComposeProof is not { Length: > 0 }) throw new InvalidDataException();
        var claims = (current.Volumes ?? []).Where(v => v.Binding.ApplicationId == id).ToArray();
        if (claims.Any(v => !v.Binding.ManagedCompose || !v.Binding.Valid || v.Attempts.Length != 0 ||
            v.Proof is not { Length: > 0 })) throw new InvalidDataException();
        return [.. claims.Select(v => v.Binding)];
    }

    internal static bool CommitUninstall(string root, DeploymentUninstallSelection selection, BusinessRemovalScope scope,
        Func<bool> approved, Action starting, Action? afterDecision = null)
    {
        var id = selection.ApplicationId;
        var path = Path.Combine(root, "catalog.json");
        if (!selection.MatchesRoot(root)) return false;
        var current = PinnedJsonLedger.Read<Ledger>(path, Json, out var stamp);
        if (current is not { SecretPublication: null } || stamp == null ||
            current.Applications.SingleOrDefault(a => a.Id == id) is not
                { DesiredState: ApplicationDesiredState.Retained, CatalogTemplateId: not null } ||
            current.Removals?.Any(r => r.Receipt.ApplicationId == id || r.Receipt.PlanId == selection.PlanId) == true ||
            new PinnedDirectoryReader([root]).Digest(path, stamp) != Stamp(current)) return false;
        var now = DateTimeOffset.UtcNow;
        var next = WithoutInstance(current, new(selection.PlanId, id, now), scope);
        var finish = ApplicationDeploymentSecretStore.PlanRetirement(root, id);
        if ((finish == null) != (selection.Ticket == null) || !selection.MatchesRoot(root) || !approved() ||
            selection.ExpiresAt <= DateTimeOffset.UtcNow) return false;

        // No stage file is needed. The committed catalog authorizes a deterministic
        // filter on the ciphertext ledger. A restart can finish either side of its rename.
        starting();
        stamp = PinnedJsonLedger.Save(path, next with { SecretPublication = selection.Ticket }, Json, stamp);
        afterDecision?.Invoke();
        if (finish != null)
        {
            finish();
            PinnedJsonLedger.Save(path, next, Json, stamp);
        }
        return true;
    }
}

internal sealed partial class ApplicationDeploymentSecretStore
{
    internal string? PrepareRetirement(string root, Guid id, string catalog)
    {
        if (!Monitor.IsEntered(_gate) || root != _root || _draft != _ledger) throw new InvalidDataException();
        var inputs = InspectRetained(id);
        if (inputs.Count == 0) return null;
        var next = new Ledger([.. _ledger.Entries.Where(e => e.ApplicationId != id)]);
        return Seal(new(Guid.NewGuid(), new PinnedDirectoryReader([root]).IdentifyDirectory(root),
            Hash(JsonSerializer.SerializeToUtf8Bytes(_ledger, Json)), Hash(JsonSerializer.SerializeToUtf8Bytes(next, Json)),
            catalog, true, id));
    }

    internal static Action? PlanRetirement(string root, Guid id) => PlanRetirement(root, id, null);

    private static void FinishRetirement(string root, Publication plan)
    {
        if (!plan.Published || plan.Before == null || plan.Retirement is not Guid id || id == Guid.Empty)
            throw new InvalidDataException();
        PlanRetirement(root, id, plan)?.Invoke();
    }

    private static Action? PlanRetirement(string root, Guid id, Publication? recovery)
    {
        var files = new PinnedDirectoryReader([root]);
        var path = Path.Combine(root, "secrets.json");
        var current = PinnedJsonLedger.Read<Ledger>(path, Json, out var stamp);
        if (current == null && recovery == null) return null;
        if (current?.Entries == null || stamp == null) throw new InvalidDataException();
        var before = Hash(JsonSerializer.SerializeToUtf8Bytes(current, Json));
        if (files.Digest(path, stamp) != before || recovery != null && recovery.Root != files.IdentifyDirectory(root))
            throw new InvalidDataException();
        var next = new Ledger([.. current.Entries.Where(e => e.ApplicationId != id)]);
        var after = Hash(JsonSerializer.SerializeToUtf8Bytes(next, Json));
        if (recovery != null && (after != recovery.After || before != recovery.Before && before != after))
            throw new InvalidDataException();
        if (before == after) return null;
        return () =>
        {
            if (files.Digest(path, stamp) != before) throw new InvalidDataException();
            var published = PinnedJsonLedger.Save(path, next, Json, stamp);
            if (files.Digest(path, published) != after) throw new InvalidDataException();
        };
    }
}
