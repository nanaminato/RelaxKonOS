using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

/// <summary>Resolves the current authenticated identity per call; never caches a principal in a module.</summary>
public sealed class HostGitRepositoryAccess(IServiceScopeFactory scopes, IUserExecutionTransport transport,
    IServerModeResolver mode, UserExecutionBackendSelection backend, IHttpContextAccessor http) : IGitRepositoryHost
{
    public async Task RequireCurrentAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = http.HttpContext;
        var guard = context?.Features.Get<Endpoints.GitWorktreeEndpoints.RequestGuard>();
        // Direct in-process module calls have no HTTP endpoint. A routed request always needs a captured scope.
        if (guard is null ? context?.GetEndpoint() is not null : !await guard.IsCurrentAsync())
            throw new Endpoints.GitWorktreeEndpoints.DispatchDeniedException();
        cancellationToken.ThrowIfCancellationRequested();
    }

    public bool UsesHelper => mode.Mode == ServerMode.System && backend.Backend == UserExecutionBackend.Helper;
    public GitConsoleScope? ConsoleScope => http.HttpContext?.Features.Get<GitConsoleScope>();
    public Guid? CurrentUserId => Guid.TryParse(http.HttpContext?.User.FindFirstValue("sub")
        ?? http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private UserExecutionContext CurrentContext()
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUserExecutionContextResolver>().Resolve(
            http.HttpContext?.User ?? throw new InvalidOperationException("Authenticated identity required."));
    }
    public string UserHomeDirectory => CurrentContext().Identity.HomeDirectory;
    public bool IsPathWithin(string root, string candidate) => PathSafety.IsWithin(root, candidate);
    public Task<GitDirectoryPage> SearchDirectoryAsync(string path, string expected, int? offset, CancellationToken ct) =>
        FileCallAsync<GitDirectoryPage>(UserExecutionOperationKind.GitSearchDirectory, path, null, null, null, ct, expected, offset);
    public Task<string> PlainRevisionAsync(string path, CancellationToken ct) =>
        FileCallAsync<string>(UserExecutionOperationKind.GitPlainRevision, path, null, null, null, ct);
    public Task<string> DirectoryIdentityAsync(string path, CancellationToken cancellationToken) =>
        FileCallAsync<string>(UserExecutionOperationKind.GitDirectoryIdentity, path, null, null, null, cancellationToken);
    public async Task<IDisposable?> AcquireWriteAsync(string common, string root, string admin, CancellationToken cancellationToken)
    {
        var lease = await GitWriteCoordinator.AcquireAsync(common, root, admin, cancellationToken);
        if (lease is null) return null;
        try
        {
            await RequireCurrentAsync(cancellationToken);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public async Task<GitHostCommandResult> ExecuteHelperAsync(string root, IReadOnlyList<string> arguments,
        GitCredentialRequest? credentials, CancellationToken cancellationToken)
    {
        await RequireCurrentAsync(cancellationToken);
        if (!UsesHelper) throw new InvalidOperationException("Git Helper execution is unavailable.");
        if (!UserExecutionGitPolicy.IsAllowed(arguments)) return new GitHostCommandResult(false, "", "git_domain_arguments_rejected");
        if (http.HttpContext?.User is null) return new GitHostCommandResult(false, "", "user_execution_context_unavailable");
        try
        {
            var response = await transport.ExecuteAsync(new UserExecutionRequest(CurrentContext().Identity, UserExecutionOperationKind.GitExecute,
                Path: root, GitArguments: arguments, GitCredentials: credentials is null ? null : new GitExecutionCredentials(credentials.Username, credentials.Password),
                OperationId: Guid.NewGuid()), cancellationToken);
            if (!response.Success || string.IsNullOrWhiteSpace(response.OutputBase64))
                return new GitHostCommandResult(false, "", response.ProblemCode == UserExecutionProblemCode.NotFound ? "path_not_found" : "user_execution_unavailable");
            var value = JsonSerializer.Deserialize<GitExecutionResult>(Convert.FromBase64String(response.OutputBase64), RelaxKonOsJsonOptions.Default);
            return value is null ? new GitHostCommandResult(false, "", "user_execution_invalid_result") : new GitHostCommandResult(value.Success, value.Output, value.Error, value.ExitCode);
        }
        catch (Exception error) when (error is UserExecutionException or InvalidOperationException or JsonException or FormatException)
        { return new GitHostCommandResult(false, "", "user_execution_unavailable"); }
    }

    private async Task<T> FileCallAsync<T>(UserExecutionOperationKind operation, string root, string? relative,
        string? content, string? expectedHash, CancellationToken cancellationToken, string? rootId = null, int? offset = null,
        IReadOnlyList<string>? gitPaths = null)
    {
        await RequireCurrentAsync(cancellationToken);
        if (mode.Mode == ServerMode.System)
        {
            var response = await transport.ExecuteAsync(new UserExecutionRequest(CurrentContext().Identity, operation, Path: root, FileName: relative,
                ContentBase64: content, ExpectedSha256: expectedHash, OperationId: Guid.NewGuid(), GitRootIdentity: rootId, Offset: offset, GitPaths: gitPaths), cancellationToken);
            if (!response.Success && rootId is not null)
                throw new UserExecutionException(response.ProblemCode, "Worktree file access failed.");
            if (!response.Success || response.OutputBase64 is null) throw new InvalidOperationException("Conflict file access is unavailable.");
            return JsonSerializer.Deserialize<T>(Convert.FromBase64String(response.OutputBase64), RelaxKonOsJsonOptions.Default)!;
        }
        cancellationToken.ThrowIfCancellationRequested();
        object? value = operation switch
        {
            UserExecutionOperationKind.GitFileRevisions => GitDirectoryIdentity.FileRevisions(root, rootId!, gitPaths!, cancellationToken),
            UserExecutionOperationKind.GitTextRead => GitDirectoryIdentity.ReadText(root, rootId!, relative!),
            UserExecutionOperationKind.GitTextWrite => GitDirectoryIdentity.WriteText(root, rootId!, relative!,
                Convert.FromBase64String(content!), expectedHash!),
            UserExecutionOperationKind.GitDirectoryIdentity => GitDirectoryIdentity.Read(root),
            UserExecutionOperationKind.GitSearchDirectory => GitDirectoryIdentity.Search(root, rootId!, offset, cancellationToken),
            UserExecutionOperationKind.GitPlainRevision => GitDirectoryIdentity.PlainRevision(root),
            UserExecutionOperationKind.FileGetInfo => new LocalFileService(mode).GetInfo(root),
            UserExecutionOperationKind.GitConflictSnapshot => GitConflictFileAccess.Read(root, relative!),
            UserExecutionOperationKind.GitConflictWrite => GitConflictFileAccess.Write(root, relative!, Convert.FromBase64String(content!), expectedHash!),
            _ => throw new ArgumentException("Invalid conflict I/O operation."),
        };
        return (T)value!;
    }
    public Task<FileSystemEntryDto?> GetInfoAsync(string path, CancellationToken cancellationToken) =>
        FileCallAsync<FileSystemEntryDto?>(UserExecutionOperationKind.FileGetInfo, path, null, null, null, cancellationToken);
    public Task<string?[]> FileRevisionsAsync(GitWorktreeTarget target, IReadOnlyList<string> paths, CancellationToken ct) =>
        FileCallAsync<string?[]>(UserExecutionOperationKind.GitFileRevisions, target.Root, null, null, null, ct,
            target.RootId, gitPaths: paths);
    public Task<byte[]> ReadTextAsync(GitWorktreeTarget target, string relative, CancellationToken ct) =>
        FileCallAsync<byte[]>(UserExecutionOperationKind.GitTextRead, target.Root, relative, null, null, ct, target.RootId);
    public Task<bool> WriteTextAsync(GitWorktreeTarget target, string relative, byte[] content, string version, CancellationToken ct) =>
        FileCallAsync<bool>(UserExecutionOperationKind.GitTextWrite, target.Root, relative,
            Convert.ToBase64String(content), version, ct, target.RootId);
    public Task<GitConflictSnapshot> ReadConflictAsync(string root, string relative, CancellationToken cancellationToken) =>
        FileCallAsync<GitConflictSnapshot>(UserExecutionOperationKind.GitConflictSnapshot, root, relative, null, null, cancellationToken);
    public Task<bool> WriteConflictAsync(string root, string relative, string contentBase64, string expectedHash, CancellationToken cancellationToken) =>
        FileCallAsync<bool>(UserExecutionOperationKind.GitConflictWrite, root, relative, contentBase64, expectedHash, cancellationToken);

    private sealed record GitExecutionResult(bool Success, int ExitCode, string Output, string Error);
}
