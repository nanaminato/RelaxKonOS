using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Protected store for application secret values. Only the ciphertext is persisted, and callers
/// receive plaintext solely to build a container environment for the operation in flight. The
/// version counter is what a revision references, so a rollback can prove which secret it needs
/// without the value ever entering a revision snapshot or the operation ledger.
/// </summary>
internal sealed partial class ApplicationDeploymentSecretStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _root;
    private readonly IDataProtector _protector;
    private readonly ApplicationDeploymentCatalogStore _catalog;
    private Ledger _ledger = new([]);
    private bool _unavailable;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public ApplicationDeploymentSecretStore(IHostEnvironment environment, ApplicationDeploymentOptions options, IDataProtectionProvider protection,
        ApplicationDeploymentCatalogStore catalog)
    {
        this._catalog = catalog;
        _root = ConfiguredRoot(environment, options);
        _path = Path.Combine(_root, "secrets.json");
        _protector = protection.CreateProtector("RelaxKonOS.ApplicationDeployments.Secrets.v1");
        _publication = protection.CreateProtector("RelaxKonOS.ApplicationDeployments.SecretPublication.v1");
        try
        {
            catalog.RecoverSecrets(this);
            if (!File.Exists(_path)) return;
            _ledger = JsonSerializer.Deserialize<Ledger>(File.ReadAllText(_path), Json) ?? throw new JsonException();
            if (_ledger.Entries is null
                || _ledger.Entries.Select(Entry).Distinct(StringComparer.Ordinal).Count() != _ledger.Entries.Length
                || _ledger.Entries.Any(x => !Valid(x))) throw new JsonException();
        }
        catch { _unavailable = true; }
    }

    /// <summary>Stores a new secret version and returns it. The previous version stays readable so a
    /// running revision can still be rolled back until it is explicitly replaced.</summary>
    public int Set(Guid applicationId, string name, string value)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var source = _draft ?? _ledger;
            var existing = source.Entries.Where(x => x.ApplicationId == applicationId && x.Name == name).ToArray();
            var version = existing.Select(x => x.Version).DefaultIfEmpty(0).Max() + 1;
            var protectedValue = _protector.Protect(value);
            // A revision names the exact secret version it needs. Retaining merely the newest
            // versions breaks a catalogued rollback after several rotations, so every version
            // referenced by a retained revision (or the current definition) is protected. Three
            // newest values remain for a just-failed rotation to be retried.
            var required = RequiredVersions(applicationId, name);
            var versions = existing.Append(new SecretEntry(applicationId, name, version, protectedValue)).ToArray();
            var preserved = versions.Where(entry => required.Contains(entry.Version))
                .Concat(versions.OrderByDescending(entry => entry.Version).Take(3)).DistinctBy(entry => entry.Version);
            // Prune only the rotated application's named secret. Applying its required-version set
            // to another secret would discard versions referenced by that other secret's revisions.
            var trimmed = source.Entries.Where(x => x.ApplicationId != applicationId || x.Name != name)
                .Concat(preserved)
                .ToArray();
            if (_draft is null) Commit(new Ledger(trimmed));
            else _draft = new Ledger(trimmed);
            return version;
        }
    }

    /// <summary>Resolves a secret for immediate use. A missing version fails loudly rather than
    /// silently starting a container without its credentials.</summary>
    public string Reveal(Guid applicationId, string name, int version)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var entry = _ledger.Entries.FirstOrDefault(x => x.ApplicationId == applicationId && x.Name == name && x.Version == version)
                ?? throw new ApplicationDeploymentException(Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.SecretVersionMissing, 409);
            try { return _protector.Unprotect(entry.ProtectedValue); }
            catch (CryptographicException) { throw new ApplicationDeploymentException(Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.StoreUnavailable, 503); }
        }
    }

    public bool Has(Guid applicationId, string name, int version)
    {
        lock (_gate) { EnsureAvailable(); return _ledger.Entries.Any(x => x.ApplicationId == applicationId && x.Name == name && x.Version == version); }
    }

    public void RemoveAll(Guid applicationId)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var retained = _ledger.Entries.Where(x => x.ApplicationId != applicationId).ToArray();
            if (retained.Length == _ledger.Entries.Length) return;
            Commit(new Ledger(retained));
        }
    }

    public int Version(Guid applicationId, string name)
    {
        lock (_gate)
        {
            EnsureAvailable();
            return _ledger.Entries.Where(x => x.ApplicationId == applicationId && x.Name == name).Select(x => x.Version).DefaultIfEmpty(0).Max();
        }
    }

    /// <summary>
    /// Writes the secret entries of one revision into a read-only mount source and returns its host
    /// directory. Only declared entries become files, and the directory is created with owner-only
    /// permissions so a container cannot read another revision's material.
    /// </summary>
    public string Materialize(Guid applicationId, Guid revisionId, IReadOnlyList<ApplicationConfigRecord> configuration)
    {
        var directory = Path.Combine(_root, "mounts", applicationId.ToString("N"), revisionId.ToString("N"));
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var entry in configuration.Where(x => x.IsSecret))
        {
            if (!ApplicationDeploymentValidation.IsValidEnvironmentName(entry.Name))
                throw new ApplicationDeploymentException(Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.InvalidRequest, 400);
            var value = Reveal(applicationId, entry.Name, entry.SecretVersion);
            var target = Path.Combine(directory, entry.Name);
            File.WriteAllText(target, value, new UTF8Encoding(false));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return directory;
    }

    /// <summary>Removes the mount material of one revision. It never touches another revision.</summary>
    public void ReleaseMaterialized(Guid applicationId, Guid revisionId)
    {
        var directory = Path.Combine(_root, "mounts", applicationId.ToString("N"), revisionId.ToString("N"));
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Removes every secret value and mount source of one application.</summary>
    public void RemoveApplication(Guid applicationId)
    {
        RemoveAll(applicationId);
        var directory = Path.Combine(_root, "mounts", applicationId.ToString("N"));
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Entry(SecretEntry entry) => $"{entry.ApplicationId:D}\n{entry.Name}\n{entry.Version}";

    private HashSet<int> RequiredVersions(Guid applicationId, string name)
    {
        var required = _catalog.ReadRevisions(applicationId)
            .SelectMany(revision => revision.Configuration)
            .Where(entry => entry.IsSecret && string.Equals(entry.Name, name, StringComparison.Ordinal))
            .Select(entry => entry.SecretVersion)
            .ToHashSet();
        required.UnionWith(_catalog.ReceiptVersions(applicationId, name));
        var current = _catalog.Find(applicationId)?.Configuration
            .FirstOrDefault(entry => entry.IsSecret && string.Equals(entry.Name, name, StringComparison.Ordinal));
        if (current is { } entry) required.Add(entry.SecretVersion);
        return required;
    }

    private void Commit(Ledger next)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
            using (var stream = new FileStream(_path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(_path + ".tmp", _path, overwrite: true);
            _ledger = next;
        }
        catch
        {
            _unavailable = true;
            throw new ApplicationDeploymentException(Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
        }
    }

    private void EnsureAvailable()
    {
        if (_unavailable) throw new ApplicationDeploymentException(Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
    }

    private static bool Valid(SecretEntry entry) => entry.ApplicationId != Guid.Empty
        && ApplicationDeploymentValidation.IsValidEnvironmentName(entry.Name)
        && entry.Version >= 1
        && entry.ProtectedValue is { Length: >= 16 and <= 65536 };

    private sealed record SecretEntry(Guid ApplicationId, string Name, int Version, string ProtectedValue);
    private sealed record Ledger(SecretEntry[] Entries);

    /// <summary>Versioned secret material is never logged; this keeps diagnostics free of ciphertext.</summary>
    public static string Describe(Guid applicationId, string name, int version)
    {
        var reference = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{applicationId:D}\n{name}")))[..16];
        return $"{reference}#{version}";
    }
}
