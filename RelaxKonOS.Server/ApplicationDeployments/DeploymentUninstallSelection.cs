using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.ApplicationDeployments;

// Only the live stores and the installation's registered inventory can supply paths.
// An offline approval contains two path digests, never the paths themselves.
internal sealed record DeploymentUninstallRoots(string Catalog, string Secrets)
{
    internal bool Separate => Catalog != Secrets;
    internal string CatalogDigest => ApplicationDeploymentValidation.Reference(Catalog);
    internal string SecretsDigest => ApplicationDeploymentValidation.Reference(Secrets);

    internal string Fingerprint(Guid id) => Fingerprint(id, pending: false);

    // The catalog and ciphertext are replaced separately. While a decision is
    // pending, both directories and the operation history must stay unchanged.
    internal string RetirementContext(Guid id) => Fingerprint(id, pending: true);

    private string Fingerprint(Guid id, bool pending)
    {
        if (Separate && UninstallPlanCoordinator.MayOverlap(Catalog, Secrets, OperatingSystem.IsWindows()))
            throw new InvalidDataException();
        var files = new PinnedDirectoryReader(Separate ? [Catalog, Secrets] : [Catalog]);
        var catalog = files.IdentifyDirectory(Catalog);
        var secrets = files.IdentifyDirectory(Secrets);
        if (Separate)
        {
            if (catalog == secrets) throw new InvalidDataException();
            ApplicationDeploymentSecretStore.RequirePrivateRoot(Secrets);
        }
        CheckMounts(files, Secrets, id);
        if (Separate) CheckMounts(files, Catalog, id);

        string Describe(string directory, string name, bool optional = false)
        {
            var path = Path.Combine(directory, name);
            if (optional)
            {
                try { _ = File.GetAttributes(path); }
                catch (FileNotFoundException) { return "-"; }
            }
            var stamp = files.Identify(path);
            return stamp + files.Digest(path, stamp);
        }
        var digest = ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(new
        {
            CatalogDigest, SecretsDigest, catalog, secrets,
            operations = Describe(Catalog, "operations.json"),
            definitions = pending ? null : Describe(Catalog, "catalog.json"),
            inputs = pending ? null : Describe(Secrets, "secrets.json", optional: true)
        }));
        if (files.IdentifyDirectory(Catalog) != catalog || files.IdentifyDirectory(Secrets) != secrets)
            throw new InvalidDataException();
        return digest;
    }

    internal static void CheckMounts(PinnedDirectoryReader files, string root, Guid id)
    {
        var parent = Path.Combine(root, "mounts");
        var mounts = Path.Combine(parent, id.ToString("N"));
        try { _ = File.GetAttributes(parent); }
        catch (FileNotFoundException) { return; }
        var parentStamp = files.IdentifyDirectory(parent);
        try { _ = File.GetAttributes(mounts); }
        catch (FileNotFoundException) { return; }
        var stamp = files.IdentifyDirectory(mounts);
        if (Directory.EnumerateFileSystemEntries(mounts).Any() || stamp != files.IdentifyDirectory(mounts) ||
            parentStamp != files.IdentifyDirectory(parent)) throw new InvalidDataException();
    }

    public override string ToString() => nameof(DeploymentUninstallRoots);
}

internal sealed record DeploymentUninstallSelection(string PlanId, Guid ApplicationId, DateTimeOffset ExpiresAt,
    string Engine, string RootDigest, string SecretRootDigest, string Snapshot, string? Ticket)
{
    internal const string Kind = "application-deployments.instances";
    internal string Revision => ApplicationDeploymentValidation.Reference(Engine + RootDigest + SecretRootDigest + Snapshot);
    internal bool Valid => (OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) &&
        BrowserApiRoutes.IsRemovalPlanId(PlanId) && ApplicationId != Guid.Empty &&
        ApplicationDeploymentValidation.IsValidReference(Engine, 64) &&
        ApplicationDeploymentValidation.IsValidReference(RootDigest, 64) &&
        ApplicationDeploymentValidation.IsValidReference(SecretRootDigest, 64) &&
        ApplicationDeploymentValidation.IsValidReference(Snapshot, 64) &&
        Ticket is null or { Length: > 0 and <= 2048 };

    internal bool Bind(RelaxKonOsDbContext db, string server, Action<DeploymentUninstallRoots>? bind)
    {
        if (!Valid || DeploymentStorageRoots.ResolveForUninstall(server, db,
            ApplicationDeploymentOptions.DefaultDirectoryName, RootDigest) is not { } root) return false;
        var secrets = SecretRootDigest == RootDigest ? root :
            DeploymentStorageRoots.ResolveForUninstall(server, db, null, SecretRootDigest);
        if (secrets == null) return false;
        var roots = new DeploymentUninstallRoots(root, secrets);
        try
        {
            var pinned = new PinnedDirectoryReader([server]);
            var catalogStamp = pinned.IdentifyDirectory(root);
            var secretStamp = pinned.IdentifyDirectory(secrets);
            if (!MatchesRoots(roots) || pinned.IdentifyDirectory(root) != catalogStamp ||
                pinned.IdentifyDirectory(secrets) != secretStamp) return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A registered path can become a mount, a link, or disappear after review.
            // Never pass an unverified pair to the offline executor.
            return false;
        }
        bind?.Invoke(roots);
        return true;
    }

    internal bool MatchesRoots(DeploymentUninstallRoots roots) => Valid && roots.CatalogDigest == RootDigest &&
        roots.SecretsDigest == SecretRootDigest && roots.Fingerprint(ApplicationId) == Snapshot;

    internal bool VerifyEngine(DeploymentUninstallRoots roots, CancellationToken ct)
    {
        try
        {
            if (!MatchesRoots(roots)) return false;
            var claims = ApplicationDeploymentCatalogStore.ReadUninstallClaims(roots.Catalog, ApplicationId, Engine);
            using var reader = Docker.LocalDockerInventoryReader.OpenUninstallEngine();
            return reader.DetachedDeploymentAsync(ApplicationId, ct, claims)
                .GetAwaiter().GetResult() == Engine && MatchesRoots(roots);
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
        if (Find(id) is not { DesiredState: ApplicationDesiredState.Retained } retained ||
            !retained.ManagedCompose && retained.RetainedEngine != engine) throw new InvalidDataException();
        var root = Path.GetDirectoryName(_path)!;
        var roots = new DeploymentUninstallRoots(root, secrets.RetirementRoot);
        var snapshot = roots.Fingerprint(id);
        operations.RequireSnapshot(root);
        _ = RemovalStamp(id);
        var next = WithoutInstance(_ledger, new(review.PlanId, id, default), scope);
        var ticket = secrets.PrepareRetirement(roots, id, Stamp(next));
        if (snapshot != roots.Fingerprint(id)) throw new InvalidDataException();
        return new(review.PlanId, id, review.ExpiresAt, engine, roots.CatalogDigest, roots.SecretsDigest, snapshot, ticket);
    }

    // The sealed pre-stop snapshot includes the complete ledger, including all claim
    // proofs. Offline execution never needs to unlock secrets or accept names from the caller.
    internal static DeploymentVolumeBinding[]? ReadUninstallClaims(string root, Guid id, string engine)
    {
        var path = Path.Combine(root, "catalog.json");
        var current = PinnedJsonLedger.Read<Ledger>(path, Json, out var stamp);
        if (current is not { SecretPublication: null } || stamp == null ||
            new PinnedDirectoryReader([root]).Digest(path, stamp) != Stamp(current) ||
            current.Applications.SingleOrDefault(a => a.Id == id) is not
                { DesiredState: ApplicationDesiredState.Retained, CatalogTemplateId: not null } app) throw new InvalidDataException();
        if (!app.ManagedCompose)
        {
            if (app.RetainedEngine != engine || !ApplicationDeploymentValidation.IsValidReference(engine, 64))
                throw new InvalidDataException();
            return null;
        }
        if (app.ManagedComposeProof is not { Length: > 0 }) throw new InvalidDataException();
        var claims = (current.Volumes ?? []).Where(v => v.Binding.ApplicationId == id).ToArray();
        if (claims.Any(v => !v.Binding.ManagedCompose || !v.Binding.Valid || v.Attempts.Length != 0 ||
            v.Proof is not { Length: > 0 })) throw new InvalidDataException();
        return [.. claims.Select(v => v.Binding)];
    }

    internal static bool CommitUninstall(DeploymentUninstallRoots roots, DeploymentUninstallSelection selection, BusinessRemovalScope scope,
        Func<bool> approved, Action starting, Action? afterDecision = null)
    {
        var root = roots.Catalog;
        var id = selection.ApplicationId;
        var path = Path.Combine(root, "catalog.json");
        if (!selection.MatchesRoots(roots)) return false;
        var current = PinnedJsonLedger.Read<Ledger>(path, Json, out var stamp);
        if (current is not { SecretPublication: null } || stamp == null ||
            current.Applications.SingleOrDefault(a => a.Id == id) is not
                { DesiredState: ApplicationDesiredState.Retained, CatalogTemplateId: not null } ||
            current.Removals?.Any(r => r.Receipt.ApplicationId == id || r.Receipt.PlanId == selection.PlanId) == true ||
            new PinnedDirectoryReader([root]).Digest(path, stamp) != Stamp(current)) return false;
        var now = DateTimeOffset.UtcNow;
        var next = WithoutInstance(current, new(selection.PlanId, id, now), scope);
        var finish = ApplicationDeploymentSecretStore.PlanRetirement(roots.Secrets, id);
        var context = finish == null ? null : roots.RetirementContext(id);
        if ((finish == null) != (selection.Ticket == null) || !selection.MatchesRoots(roots) || !approved() ||
            selection.ExpiresAt <= DateTimeOffset.UtcNow) return false;

        // No stage file is needed. The committed catalog authorizes a deterministic
        // filter on the ciphertext ledger. A restart can finish either side of its rename.
        starting();
        var pending = next with { SecretPublication = selection.Ticket };
        stamp = PinnedJsonLedger.Save(path, pending, Json, stamp);
        afterDecision?.Invoke();
        if (finish != null)
        {
            void CheckDecision()
            {
                if (roots.RetirementContext(id) != context ||
                    new PinnedDirectoryReader([root]).Digest(path, stamp) != Stamp(pending))
                    throw new InvalidDataException();
            }
            CheckDecision();
            finish();
            CheckDecision();
            PinnedJsonLedger.Save(path, next, Json, stamp);
        }
        return true;
    }
}

internal sealed partial class ApplicationDeploymentSecretStore
{
    internal string RetirementRoot => _root;
    internal static void RequirePrivateRoot(string path) => RequirePrivate(path, directory: true);

    internal string? PrepareRetirement(DeploymentUninstallRoots roots, Guid id, string catalog)
    {
        if (!Monitor.IsEntered(_gate) || roots.Secrets != _root || _draft != _ledger) throw new InvalidDataException();
        var inputs = InspectRetained(id);
        if (inputs.Count == 0) return null;
        var next = new Ledger([.. _ledger.Entries.Where(e => e.ApplicationId != id)]);
        var files = new PinnedDirectoryReader([_root]);
        return Seal(new(Guid.NewGuid(), files.IdentifyDirectory(_root),
            Hash(JsonSerializer.SerializeToUtf8Bytes(_ledger, Json)), Hash(JsonSerializer.SerializeToUtf8Bytes(next, Json)),
            catalog, true, id, roots.RetirementContext(id), files.Identify(_path)));
    }

    internal static Action? PlanRetirement(string root, Guid id) => PlanRetirement(root, id, null);

    private static void FinishRetirement(DeploymentUninstallRoots roots, Publication plan)
    {
        if (!plan.Published || plan.Before == null || plan.Retirement is not Guid id || id == Guid.Empty ||
            plan.RetirementContext != roots.RetirementContext(id) || plan.RetirementFile is not { Length: 64 })
            throw new InvalidDataException();
        PlanRetirement(roots.Secrets, id, plan)?.Invoke();
        if (plan.RetirementContext != roots.RetirementContext(id)) throw new InvalidDataException();
    }

    private static Action? PlanRetirement(string root, Guid id, Publication? recovery)
    {
        var files = new PinnedDirectoryReader([root]);
        DeploymentUninstallRoots.CheckMounts(files, root, id);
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
        // A completed atomic rename has a new file identity. Only the exact
        // original may be replaced when the protected decision still needs a write.
        if (before == after) return null;
        if (recovery != null && recovery.RetirementFile != stamp) throw new InvalidDataException();
        return () =>
        {
            DeploymentUninstallRoots.CheckMounts(files, root, id);
            if (files.Digest(path, stamp) != before) throw new InvalidDataException();
            var published = PinnedJsonLedger.Save(path, next, Json, stamp);
            if (files.Digest(path, published) != after) throw new InvalidDataException();
        };
    }
}
