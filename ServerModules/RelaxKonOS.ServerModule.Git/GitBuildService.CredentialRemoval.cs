using System.Security.Cryptography;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.ServerModule.Git.Contracts;
using static RelaxKonOS.ServerModule.Git.Contracts.GitBuildLedger;

namespace RelaxKonOS.ServerModule.Git;

public sealed partial class GitBuildService
{
    private string? _revision;
    private readonly Dictionary<Guid, int> _credentialReaders = [];

    // Ref resolution and enumeration also hand a credential to a child process.
    // A build worker already owns an active entry through its final cleanup.
    private CredentialUse? ReserveCredential(Guid owner, Guid? credentialId)
    {
        if (credentialId is not { } id) return null;
        lock (_gate)
        {
            var value = Token(owner, id)!;
            _credentialReaders[id] = _credentialReaders.GetValueOrDefault(id) + 1;
            return new CredentialUse(value, () =>
            {
                lock (_gate)
                {
                    if (--_credentialReaders[id] == 0) _credentialReaders.Remove(id);
                }
            });
        }
    }

    private sealed class CredentialUse(string value, Action release) : IDisposable
    {
        public string Value { get; } = value;
        public void Dispose() => release();
    }

    private bool CanRemove(Guid owner, Guid id) =>
        !_recoveryRequired && _active.Count == 0 && !_credentialReaders.ContainsKey(id) &&
        _ledger.Credentials.Any(c => c.Id == id && c.Owner == owner);

    public string? CredentialRemovalRevision(Guid owner, Guid credentialId)
    {
        lock (_gate)
        {
            Ensure();
            return CanRemove(owner, credentialId) && IsCurrent() ? _revision : null;
        }
    }

    public bool RemoveCredential(Guid owner, Guid workspace, Guid credentialId, string planId,
        string revision, Func<bool> canCommit, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Ensure();
            if (owner == Guid.Empty || workspace == Guid.Empty || !GitApiRoutes.IsBuildCredentialRemovalPlan(planId) ||
                _ledger.CredentialRemovals.Any(r => r.PlanId == planId) || revision != _revision ||
                !CanRemove(owner, credentialId) || !IsCurrent()) return false;
            bool Current() => !cancellationToken.IsCancellationRequested && canCommit();
            if (!Current()) return false;
            return Save(_ledger with
            {
                Credentials = [.. _ledger.Credentials.Where(c => c.Id != credentialId)],
                CredentialRemovals = [.. _ledger.CredentialRemovals, new CredentialRemoval(owner, workspace, planId, credentialId)]
            }, Current);
        }
    }

    public GitCredentialRemovalReceipt? CredentialRemovalReceipt(Guid owner, Guid workspace, string planId)
    {
        lock (_gate)
        {
            Ensure();
            var entry = _ledger.CredentialRemovals.SingleOrDefault(r =>
                r.Owner == owner && r.Workspace == workspace && r.PlanId == planId);
            return entry != null && IsCurrent()
                ? new(planId, GitCredentialRemovalReview.Target, entry.CredentialId) : null;
        }
    }

    private bool IsCurrent() => Matches(_path, _revision);

    private static bool Matches(string file, string? revision)
    {
        try
        {
            if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return false;
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            return input.Length <= MaximumLedgerBytes && Convert.ToHexString(SHA256.HashData(input)) == revision;
        }
        catch (FileNotFoundException) { return revision == null; }
        catch (DirectoryNotFoundException) { return revision == null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
