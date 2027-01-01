using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentSecretStore
{
    private IDataProtector DeletionProtector => _publication.CreateProtector("Deletion.v1");

    private static string Identity(Guid applicationId, Guid operationId, string request) =>
        $"{applicationId:D}\n{operationId:D}\n{request}";

    internal bool CommittedDeletion(DeploymentEntry entry)
    {
        var op = entry.Operation;
        if (op is not { Kind: DeploymentOperationKind.Delete, State: DeploymentOperationState.Running,
            Stage: DeploymentStage.CleaningUp }) return false;
        lock (_gate)
        {
            if (_catalog.PendingDeletion(op.OperationId) is not { } deletion) return false;
            EnsureAvailable();
            try
            {
                if (deletion.ApplicationId == op.ApplicationId && !_ledger.Entries.Any(e => e.ApplicationId == op.ApplicationId)
                    && DeletionProtector.Unprotect(deletion.Proof) == Identity(op.ApplicationId, op.OperationId, entry.RequestReference))
                    return true;
            }
            catch (CryptographicException) { }
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
        }
    }

    internal void CheckMaterialized(Guid applicationId, Guid revisionId)
    {
        lock (_gate) CheckFiles(applicationId, remove: false, revisionId);
    }

    // The application and all encrypted versions remain available for reinstall.
    internal void ReleaseMaterialized(Guid applicationId, Guid revisionId)
    {
        lock (_gate) CheckFiles(applicationId, remove: true, revisionId);
    }

    internal void CheckRemoval(ApplicationRecord application)
    {
        lock (_gate) CheckFiles(application.Id, remove: false);
    }

    internal void RemoveApplication(ApplicationRecord expected, Guid operationId, string request,
        BusinessRemovalScope scope, bool purge)
    {
        if (operationId == Guid.Empty || scope.UserId == Guid.Empty || scope.WorkspaceId == Guid.Empty ||
            !ApplicationDeploymentValidation.IsValidReference(request, 64))
            throw new InvalidOperationException();
        WithDefinition(() => _catalog.WithApplication(expected.Id, current =>
        {
            if (expected != current || current is { CatalogTemplateId: not null, CurrentRevisionId: not null }
                || _catalog.PendingDeletion(operationId) is not null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);

            var proof = DeletionProtector.Protect(Identity(current.Id, operationId, request));
            CheckFiles(current.Id, remove: true);
            var retained = _ledger.Entries.Where(e => e.ApplicationId != current.Id).ToArray();
            if (retained.Length != _ledger.Entries.Length) _draft = new Ledger(retained);
            _catalog.CommitDeletion(new(current.Id, operationId, proof), this, scope, purge);
            return current;
        }));
    }

    // Docker has its own operation history. Until the catalog decision, a removed container's
    // read-only inputs can still be reconstructed from the original encrypted versions.
    private void CheckFiles(Guid applicationId, bool remove, Guid? onlyRevision = null)
    {
        EnsureAvailable();
        try
        {
            if (!Exists(_root))
            {
                if (_ledger.Entries.Length != 0) throw new InvalidDataException();
                return;
            }
            var files = new PinnedDirectoryReader([_root]);
            var active = Digest(files, _path);
            if (active is null ? _ledger.Entries.Length != 0 : active != Hash(JsonSerializer.SerializeToUtf8Bytes(_ledger, Json)))
                throw new InvalidDataException();

            var root = Path.Combine(_root, "mounts", applicationId.ToString("N"));
            if (!Exists(root)) return;
            var identity = files.IdentifyDirectory(root);
            var revisions = _catalog.ReadRevisions(applicationId).ToDictionary(r => r.Id.ToString("N"), StringComparer.Ordinal);
            var directories = new Dictionary<string, string>();
            var inputs = new List<(string Path, string Stamp, string Digest)>();
            IEnumerable<string> selected;
            if (onlyRevision is { } id)
            {
                var path = Path.Combine(root, id.ToString("N"));
                if (!Exists(path)) return;
                selected = [path];
            }
            else selected = Directory.EnumerateFileSystemEntries(root);
            foreach (var directory in selected)
            {
                if (!revisions.TryGetValue(Path.GetFileName(directory), out var revision)) throw new InvalidDataException();
                directories.Add(directory, files.IdentifyDirectory(directory));
                var declared = revision.Configuration.Where(field => field.IsSecret).ToDictionary(field => field.Name, StringComparer.Ordinal);
                foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (!declared.TryGetValue(Path.GetFileName(path), out var field)) throw new InvalidDataException();
                    var bytes = Encoding.UTF8.GetBytes(Reveal(applicationId, field.Name, field.SecretVersion));
                    string digest;
                    try { digest = Hash(bytes); }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                    var stamp = files.Identify(path);
                    if (files.Digest(path, stamp, 16384) != digest) throw new InvalidDataException();
                    inputs.Add((path, stamp, digest));
                }
            }
            if (!remove) return;
            foreach (var input in inputs)
            {
                if (!files.UnlinkVerified(input.Path, input.Stamp, input.Digest, 16384))
                    throw new InvalidDataException();
            }
            foreach (var (directory, stamp) in directories)
            {
                if (!files.RemoveEmptyChild(directory, stamp)) throw new InvalidDataException();
            }
            if (onlyRevision is null && !files.RemoveEmptyChild(root, identity)) throw new InvalidDataException();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
