using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Durable idempotency ledger for immediate definition mutations. Deployment operations have their
/// own operation ledger; create/update need the same retry guarantee without pretending to be a
/// background operation. Stored receipts contain secret-version references; responses resolve saved values.
/// </summary>
internal sealed class ApplicationDeploymentDefinitionMutationStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    private Ledger _ledger = new([]);
    private bool _unavailable;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public ApplicationDeploymentDefinitionMutationStore(IHostEnvironment environment, ApplicationDeploymentOptions options)
    {
        _path = Path.Combine(environment.ContentRootPath, options.RootDirectory, "definition-mutations.json");
        try
        {
            if (!File.Exists(_path)) return;
            _ledger = JsonSerializer.Deserialize<Ledger>(File.ReadAllText(_path), Json) ?? throw new JsonException();
            if (_ledger.Entries is null || _ledger.Entries.Select(entry => entry.KeyReference).Distinct(StringComparer.Ordinal).Count() != _ledger.Entries.Length
                || _ledger.Entries.Any(entry => !Valid(entry))) throw new JsonException();
        }
        catch { _unavailable = true; }
    }

    public async Task<T> ExecuteAsync<T>(string actor, string key, string kind, string requestReference,
        Func<Task> requireControl, Func<Task<T>> action, CancellationToken ct)
    {
        ValidateKey(key);
        await _gate.WaitAsync(ct);
        try
        {
            // Another device may have taken control while this request waited behind a slow restore.
            await requireControl();
            ct.ThrowIfCancellationRequested();
            EnsureAvailable();
            var actorReference = ApplicationDeploymentValidation.Reference(actor);
            var keyReference = ApplicationDeploymentValidation.Reference(actorReference + "\n" + key);
            var existing = _ledger.Entries.FirstOrDefault(entry => entry.KeyReference == keyReference);
            if (existing is not null)
            {
                if (existing.ActorReference != actorReference || existing.Kind != kind || existing.RequestReference != requestReference)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
                return JsonSerializer.Deserialize<T>(existing.Response, Json)
                    ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
            }

            var response = await action();
            var entry = new Entry(actorReference, keyReference, kind, requestReference, JsonSerializer.Serialize(ForStorage(response), Json), DateTimeOffset.UtcNow);
            Commit(new Ledger([.. _ledger.Entries.Append(entry).OrderByDescending(item => item.CompletedAt).Take(500)]));
            return response;
        }
        finally { _gate.Release(); }
    }

    private static ApplicationDto WithoutSecretValues(ApplicationDto application) => application with
    {
        Configuration = [.. application.Configuration.Select(entry => entry.IsSecret ? entry with { Value = null } : entry)]
    };

    private static object ForStorage<T>(T response) => response switch
    {
        ApplicationDto application => WithoutSecretValues(application),
        CatalogApplicationInstallDto installed => installed with { Application = WithoutSecretValues(installed.Application) },
        _ => throw new InvalidOperationException("Unsupported definition receipt.")
    };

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
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
        }
    }

    private void EnsureAvailable()
    {
        if (_unavailable) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
    }

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Any(character => character < 33 || character > 126))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyRequired, 400);
    }

    private static bool Valid(Entry entry) => ApplicationDeploymentValidation.IsValidReference(entry.ActorReference, 64)
        && ApplicationDeploymentValidation.IsValidReference(entry.KeyReference, 64)
        && ApplicationDeploymentValidation.IsValidReference(entry.RequestReference, 64)
        && entry.Kind is "create" or "update" or "install" or "restore" or "rebind" && entry.Response is { Length: > 0 and <= 131072 } && entry.CompletedAt != default;

    private sealed record Entry(string ActorReference, string KeyReference, string Kind, string RequestReference, string Response, DateTimeOffset CompletedAt);
    private sealed record Ledger(Entry[] Entries);
}
