using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.ServerModule.Git.Contracts;

/// <summary>Validated host target passed across a module lease. Never a request-body contract.</summary>
public sealed record GitWorktreeTarget(Guid SubjectId, string Root, string RootId, string AdminId, string CommonId);

public sealed record GitConsoleScope(string Id);

public sealed record GitCredentialSetting(string Key, string ValueJson);

/// <summary>Short Host-owned credential edit; acquired only during a leased module call.</summary>
public interface IGitCredentialUpdate : IAsyncDisposable
{
    IReadOnlyList<GitCredentialSetting> Settings { get; }
    Task SaveAsync(string key, string? valueJson, CancellationToken cancellationToken);
}

public interface IGitCredentialStore
{
    Task<IReadOnlyList<GitCredentialSetting>> CredentialsAsync(Guid userId, CancellationToken cancellationToken);
    Task<GitCredentialSetting?> FindCredentialAsync(Guid userId, string key, CancellationToken cancellationToken);
    Task<IGitCredentialUpdate> BeginCredentialUpdateAsync(Guid userId, string? key, CancellationToken cancellationToken);
}

public sealed record GitHostCommandResult(bool Success, string Output, string Error, int ExitCode = -1);

/// <summary>Current caller and closed Git/file operations. No root DI, principal cache or arbitrary Helper action.</summary>
public interface IGitRepositoryHost
{
    // Recheck the original request authority immediately before native dispatch, including under a write lease.
    Task RequireCurrentAsync(CancellationToken cancellationToken);
    bool UsesHelper { get; }
    Guid? CurrentUserId { get; }
    GitConsoleScope? ConsoleScope { get; }
    string UserHomeDirectory { get; }
    bool IsPathWithin(string root, string candidate);
    Task<GitDirectoryPage> SearchDirectoryAsync(string path, string expected, int? offset, CancellationToken ct);
    Task<string> PlainRevisionAsync(string path, CancellationToken ct);
    Task<string> DirectoryIdentityAsync(string path, CancellationToken cancellationToken);
    Task<IDisposable?> AcquireWriteAsync(string common, string root, string admin, CancellationToken cancellationToken);
    Task<GitHostCommandResult> ExecuteHelperAsync(string root, IReadOnlyList<string> arguments,
        GitCredentialRequest? credentials, CancellationToken cancellationToken);
    Task<FileSystemEntryDto?> GetInfoAsync(string path, CancellationToken cancellationToken);
    Task<string?[]> FileRevisionsAsync(GitWorktreeTarget target, IReadOnlyList<string> paths, CancellationToken ct);
    Task<byte[]> ReadTextAsync(GitWorktreeTarget target, string relative, CancellationToken ct);
    Task<bool> WriteTextAsync(GitWorktreeTarget target, string relative, byte[] content, string version, CancellationToken ct);
    Task<GitConflictSnapshot> ReadConflictAsync(string root, string relative, CancellationToken cancellationToken);
    Task<bool> WriteConflictAsync(string root, string relative, string contentBase64, string expectedHash, CancellationToken cancellationToken);
}
