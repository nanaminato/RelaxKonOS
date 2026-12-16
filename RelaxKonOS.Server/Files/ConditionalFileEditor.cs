using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.Server.Files;

/// <summary>Bounded byte-preserving editor writes through the effective-user file service.</summary>
public sealed class ConditionalFileEditor(IFileService files)
{
    public async Task<ConditionalFileWriteResult?> SaveAsync(ConditionalFileWriteRequest request, CancellationToken ct)
    {
        if (request.Content is null || request.Content.Length > ConditionalFileWrite.MaximumBytes)
            throw new InvalidDataException("Editor content exceeds the size limit.");
        if (!Path.IsPathFullyQualified(request.Path)) throw new ArgumentException("An absolute path is required.");
        if (request.ExpectedVersion is { } version)
        {
            if (version.Length != 64 || !version.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid version.");
            if (!await files.WriteFileIfMatchAsync(request.Path, request.Content, version, ct)) return null;
        }
        else if (!await EditorFileCreation.TryCreateAsync(files, request.Path, request.Content, "editor", ct))
            return null;
        return new ConditionalFileWriteResult(GitTextFileWrite.Version(request.Content));
    }
}
