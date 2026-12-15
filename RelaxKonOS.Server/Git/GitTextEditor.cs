using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Git;

public sealed class GitTextEditor(IGitRepositoryHost host)
{
    private void Validate(GitWorktreeTarget target, string relative)
    {
        if (target.SubjectId == Guid.Empty || target.SubjectId != host.CurrentUserId)
            throw new UnauthorizedAccessException();
        if (!GitDirectoryIdentity.ValidTextPath(relative)) throw new ArgumentException("Invalid worktree text path.");
    }

    public async Task<TextFileDto> ReadAsync(GitWorktreeTarget target, string relative, CancellationToken ct)
    {
        Validate(target, relative);
        var bytes = await host.ReadTextAsync(target, relative, ct);
        ct.ThrowIfCancellationRequested();
        return TextFileCodec.Decode(relative, bytes);
    }

    public async Task<TextFileDto?> SaveAsync(GitWorktreeTarget target, string relative, SaveTextFileRequest request,
        Func<CancellationToken, Task<bool>> revalidate, CancellationToken ct)
    {
        Validate(target, relative);
        if (request.ExpectedVersion is not { Length: 64 } || !request.ExpectedVersion.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Invalid text version.");
        var bytes = TextFileCodec.Encode(request.Content, request.Encoding, request.Bom);
        using var lease = await host.AcquireWriteAsync(target.CommonId, target.RootId, target.AdminId, ct);
        if (lease is null || !await revalidate(ct)) return null;
        Validate(target, relative);
        ct.ThrowIfCancellationRequested();
        return await host.WriteTextAsync(target, relative, bytes, request.ExpectedVersion, ct)
            ? TextFileCodec.Decode(relative, bytes) : null;
    }
}
