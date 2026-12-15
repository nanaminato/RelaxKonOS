using System.Security.Claims;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

internal sealed record GitResolvedWorktree(Guid SubjectId, string Reference, GitWorktreeTarget Target, GitNativeWorktree Native);

/// <summary>Scoped host boundary. No database registration, favorite or credential lookup.</summary>
internal sealed class GitWorktreeResolver(GitWorktreeAuthorization authorization, GitWorktreeReferences references,
    IGitRepositoryService repositories, IGitRepositoryHost host)
{
    private async Task<(GitNativeWorktree? Native, GitWorktreeTarget? Target, string? Problem)> InspectAsync(
        string path, ObservationScope scope, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(path) || host.CurrentUserId != scope.SubjectId)
            return (null, null, "git.invalid_path");
        try
        {
            var selected = await host.DirectoryIdentityAsync(path, ct);
            var (native, error) = await repositories.DiscoverAsync(path, scope.SubjectId, ct);
            if (native is null) return (null, null, error ?? "git.discovery_failed");
            if (!host.IsPathWithin(native.Root, path)) return (null, null, "git.invalid_layout");
            var root = await host.DirectoryIdentityAsync(native.Root, ct);
            var admin = await host.DirectoryIdentityAsync(native.GitDirectory, ct);
            var common = native.CommonDirectory == native.GitDirectory ? admin
                : await host.DirectoryIdentityAsync(native.CommonDirectory, ct);
            if (string.IsNullOrWhiteSpace(selected) || selected != await host.DirectoryIdentityAsync(path, ct)
                || host.CurrentUserId != scope.SubjectId) return (null, null, "git.target_changed");
            return (native, new(scope.SubjectId, native.Root, root, admin, common), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return (null, null, "git.discovery_failed");
        }
    }

    internal async Task<(GitResolvedWorktree? Tree, string? Problem)> ResolveAsync(
        ClaimsPrincipal principal, string path, CancellationToken ct)
    {
        var scope = await authorization.CaptureAsync(principal, ct);
        if (scope is null) return (null, "git.access_denied");
        var (native, target, problem) = await InspectAsync(path, scope, ct);
        if (scope != await authorization.CaptureAsync(principal, ct)) return (null, "git.access_denied");
        ct.ThrowIfCancellationRequested();
        if (native is null || target is null) return (null, problem);
        var key = references.Issue(scope, target);
        return key is null ? (null, "git.reference_unavailable") : (new(scope.SubjectId, key, target, native), null);
    }

    internal async Task<(string Native, string Revision, Guid User)?> PlainAsync(
        ClaimsPrincipal principal, string path, CancellationToken ct)
    {
        var scope = await authorization.CaptureAsync(principal, ct);
        if (scope is null) return null;
        try
        {
            var native = await repositories.InspectPlainAsync(path, scope.SubjectId, ct);
            if (native is null || scope != await authorization.CaptureAsync(principal, ct)) return null;
            return (native, references.DirectoryRevision(scope, native), scope.SubjectId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal async Task<GitResolvedWorktree?> ResolveForOperationAsync(
        ClaimsPrincipal principal, string reference, CancellationToken ct)
    {
        GitNativeWorktree? native = null;
        Guid subject = default;
        var target = await references.ResolveAsync(reference, token => authorization.CaptureAsync(principal, token),
            async (scope, root, token) =>
            {
                var result = await InspectAsync(root, scope, token);
                native = result.Native;
                subject = scope.SubjectId;
                return result.Target;
            }, ct);
        return target is null || native is null ? null : new(subject, reference, target, native);
    }
}
