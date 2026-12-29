using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace RelaxKonOS.Server.ApplicationDeployments;

// This proof belongs to one activation. Docker names and ownership labels are reusable.
internal sealed record ManagedComposeBinding(Guid ApplicationId, Guid RevisionId, string Definition,
    string Engine, string Network, SortedDictionary<string, string> Containers, SortedDictionary<string, string> Volumes);

internal sealed partial class ApplicationDeploymentSecretStore
{
    private IDataProtector ComposeProtection(Guid app, Guid revision) =>
        _publication.CreateProtector($"ManagedCompose.v1/{app:N}/{revision:N}");

    internal string ProtectCompose(ManagedComposeBinding value) =>
        ComposeProtection(value.ApplicationId, value.RevisionId).Protect(JsonSerializer.Serialize(value, Json));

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
