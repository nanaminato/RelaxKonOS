using System.Security.Claims;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

// Only bounded host-owned traversal state survives a page. No module leases, OS handles or principals.
internal sealed class GitWorktreeSearch(TimeProvider clock)
{
    private const string Source = "git.search";
    private sealed record Node(string Path, int Depth, string? Identity = null, int Offset = 0, Node? Parent = null);
    private static bool ValidRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || path.Any(char.IsControl)
            || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            var root = PathSafety.Normalize(path);
            return Path.GetDirectoryName(root) != null && root == Path.TrimEndingDirectorySeparator(
                path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }
    private sealed record Scan(ObservationScope Scope, string[] Roots, int Depth, Stack<Node> Pending,
        HashSet<string> Found);
    private readonly Dictionary<string, (Scan Scan, long At)> _pages = new(StringComparer.Ordinal);

    private string Save(Scan scan)
    {
        lock (_pages)
        {
            var now = clock.GetTimestamp();
            foreach (var expired in _pages.Where(x => clock.GetElapsedTime(x.Value.At, now) >= TimeSpan.FromMinutes(2))
                         .Select(x => x.Key).ToArray()) _pages.Remove(expired);
            var own = _pages.Where(x => x.Value.Scan.Scope.SessionId == scan.Scope.SessionId).ToArray();
            if (own.Length >= 4) _pages.Remove(own.MinBy(x => x.Value.At).Key);
            if (_pages.Count >= 64) _pages.Remove(_pages.MinBy(x => x.Value.At).Key);
            var key = "scan_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
            _pages.Add(key, (scan, now));
            return key;
        }
    }

    private Scan? Start(GitDiscoverRequest request, ObservationScope scope)
    {
        var roots = request.Roots.Select(PathSafety.Normalize).Distinct(StringComparer.Ordinal).ToArray();
        if (request.Cursor is null)
            return new(scope, roots, request.MaxDepth, new(roots.Reverse().Select(x => new Node(x, 0))), new());
        lock (_pages)
        {
            if (!_pages.TryGetValue(request.Cursor, out var page) || page.Scan.Scope != scope
                || request.MaxDepth != page.Scan.Depth || !page.Scan.Roots.SequenceEqual(roots)
                || clock.GetElapsedTime(page.At) >= TimeSpan.FromMinutes(2)) return null;
            _pages.Remove(request.Cursor);
            return page.Scan;
        }
    }

    internal async Task<IResult> RunAsync(GitDiscoverRequest request, ClaimsPrincipal principal,
        GitWorktreeAuthorization auth, IGitRepositoryHost host, IGitRepositoryService git, CancellationToken ct)
    {
        if (request.Roots is not { Count: > 0 and <= 4 } || request.MaxDepth is < 0 or > 3
            || request.Cursor is { Length: not 53 }
            || request.Roots.Any(path => !ValidRoot(path))) return Results.BadRequest();
        var scope = await auth.CaptureSearchAsync(principal, ct);
        if (scope == null || host.CurrentUserId != scope.SubjectId) return Results.Forbid();
        var scan = Start(request, scope);
        if (scan == null) return Results.Conflict();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        var token = linked.Token;
        var results = new List<GitWorktreeCandidate>();
        var verified = new HashSet<Node>();
        var visited = 0;
        var succeeded = false;
        var incomplete = false;
        while (scan.Pending.TryPeek(out var node) && visited++ < 1000 && results.Count < 50 && !deadline.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Revalidate queued ancestors once per page before traversing their pending children.
                for (var parent = node.Parent; parent != null; parent = parent.Parent)
                {
                    if (verified.Contains(parent)) continue;
                    var boundary = await host.SearchDirectoryAsync(parent.Path, parent.Identity!, null, token);
                    if (boundary.Candidate || boundary.Bare) throw new IOException("Search boundary changed.");
                    verified.Add(parent);
                }
                var key = node.Identity ?? await host.DirectoryIdentityAsync(node.Path, token);
                var page = await host.SearchDirectoryAsync(node.Path, key,
                    node.Depth < scan.Depth ? node.Offset : null, token);
                token.ThrowIfCancellationRequested();
                if (page.Candidate && !scan.Found.Contains(key))
                {
                    var root = await git.FindWorktreeRootAsync(node.Path, scope.SubjectId, token);
                    token.ThrowIfCancellationRequested();
                    if (root == null || !string.Equals(root, node.Path, PathSafety.Comparison)
                        || await host.DirectoryIdentityAsync(root, token) != key)
                        throw new IOException("Unverified candidate.");
                    scan.Found.Add(key);
                    results.Add(new(root, Path.GetFileName(root)));
                }
                scan.Pending.Pop();
                succeeded = true;
                incomplete |= page.Incomplete;
                if (page.NextOffset is int next) scan.Pending.Push(node with { Identity = key, Offset = next });
                var ancestor = node with { Identity = key };
                verified.Add(ancestor);
                foreach (var child in page.Children.Reverse())
                    scan.Pending.Push(new(Path.Combine(node.Path, child.Name), node.Depth + 1, child.Identity, Parent: ancestor));
                if (scan.Found.Count >= 4096 && scan.Pending.Count > 0)
                {
                    incomplete = true;
                    scan.Pending.Clear();
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested) { break; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or NotSupportedException or UserExecution.UserExecutionException)
            {
                ct.ThrowIfCancellationRequested();
                if (deadline.IsCancellationRequested) break;
                incomplete = true;
                scan.Pending.Pop();
            }
        }
        ct.ThrowIfCancellationRequested();
        if (await auth.CaptureSearchAsync(principal, ct) != scope) return Results.Forbid();
        ct.ThrowIfCancellationRequested();
        var issues = new List<ObservationIssue>();
        if (incomplete) issues.Add(new(Source, "git.search_incomplete", true));
        var more = scan.Pending.Count > 0;
        if (more) issues.Add(new(Source, "git.search_truncated", true));
        var summary = ObservationSummary.Create(clock.GetUtcNow(), [new(Source, succeeded || more
            ? ObservationSourceStatus.Succeeded : ObservationSourceStatus.Failed, issues)]);
        return Results.Ok(new GitDiscoveryPage(new(summary, results), more ? Save(scan) : null));
    }
}
