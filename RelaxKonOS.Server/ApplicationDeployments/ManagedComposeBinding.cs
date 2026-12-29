using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace RelaxKonOS.Server.ApplicationDeployments;

// This proof belongs to one activation. Docker names and ownership labels are reusable.
internal sealed record ManagedComposeBinding(Guid ApplicationId, Guid RevisionId, Guid ActivationId, string Definition,
    string Engine, string Network, SortedDictionary<string, string> Containers, SortedDictionary<string, string> Volumes)
{
    internal bool SameData(ManagedComposeBinding next) =>
        Engine == next.Engine && ApplicationId == next.ApplicationId && RevisionId == next.RevisionId &&
        Definition == next.Definition && Volumes.Count == next.Volumes.Count &&
        Volumes.All(pair => next.Volumes.GetValueOrDefault(pair.Key) == pair.Value);
}

internal sealed partial class ApplicationDeploymentSecretStore
{
    private IDataProtector ComposeProtection(Guid app, Guid revision) =>
        _publication.CreateProtector($"ManagedCompose.v1/{app:N}/{revision:N}");

    internal string ProtectCompose(ManagedComposeBinding value) =>
        ComposeProtection(value.ApplicationId, value.RevisionId).Protect(JsonSerializer.Serialize(value, Json));

    internal ManagedComposeBinding? ReadCompose(ApplicationRecord app, RevisionRecord revision)
    {
        if (app.CurrentRevisionId != revision.Id || app.Id != revision.ApplicationId ||
            app.ManagedComposeProof is not { } proof) return null;
        try
        {
            var value = JsonSerializer.Deserialize<ManagedComposeBinding>(
                ComposeProtection(app.Id, revision.Id).Unprotect(proof), Json);
            return value?.ApplicationId == app.Id && value.RevisionId == revision.Id && value.ActivationId != Guid.Empty &&
                value.Definition == revision.InputReference && value.Containers is not null && value.Volumes is not null
                ? value : null;
        }
        catch (Exception error) when (error is CryptographicException or JsonException) { return null; }
    }

    internal bool MatchesCompose(string? proof, ManagedComposeBinding observed)
    {
        if (string.IsNullOrEmpty(proof)) return false;
        try
        {
            var actual = ComposeProtection(observed.ApplicationId, observed.RevisionId).Unprotect(proof);
            return actual == JsonSerializer.Serialize(observed, Json);
        }
        catch (CryptographicException) { return false; }
    }
}
