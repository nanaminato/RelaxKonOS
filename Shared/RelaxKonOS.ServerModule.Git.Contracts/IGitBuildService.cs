using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.ServerModule.Git.Contracts;

/// <summary>
/// The Git build ledger as the routes see it. The implementation is owned by the module runtime, so the
/// Host only holds a gate that takes a residency lease per call; this interface is not a second public
/// API and deliberately has no Dispose member — disposal belongs to the runtime, not to a caller.
/// </summary>
public interface IGitBuildService
{
    GitBuildCredentialDto[] Credentials(Guid owner);

    GitBuildCredentialDto SetCredential(Guid owner, GitBuildCredentialRequest request, Func<bool> current);

    string? CredentialRemovalRevision(Guid owner, Guid credentialId);

    bool RemoveCredential(Guid owner, Guid workspace, Guid credentialId, string planId,
        string revision, Func<bool> canCommit, CancellationToken cancellationToken);

    GitCredentialRemovalReceipt? CredentialRemovalReceipt(Guid owner, Guid workspace, string planId);

    string? HistoryRemovalRevision(Guid owner, Guid operationId);

    bool RemoveHistory(Guid owner, Guid workspace, Guid operationId, string planId,
        string revision, Func<bool> canCommit, CancellationToken cancellationToken);

    GitHistoryRemovalReceipt? HistoryRemovalReceipt(Guid owner, Guid workspace, string planId);

    Task<GitBuildResolvedDto> ResolveAsync(Guid owner, GitBuildResolveRequest request, Func<bool> current, CancellationToken cancellationToken);

    Task<GitBuildRefDto[]> RefsAsync(Guid owner, GitBuildResolveRequest request, Func<bool> current, CancellationToken cancellationToken);

    GitBuildOperationDto[] Builds(Guid owner);

    GitBuildOperationDto? Get(Guid owner, Guid id);

    GitBuildOperationDto Artifact(Guid owner, Guid id);

    Task<GitBuildOperationDto> StartAsync(Guid owner, GitBuildRequest request, string idempotencyKey,
        Func<bool> current, CancellationToken cancellationToken);

    GitBuildOperationDto Cancel(Guid owner, Guid id, Func<bool> current);
}
