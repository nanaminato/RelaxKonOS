using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Server.Files;

/// <summary>Every IO runs through the request's effective-user file service.</summary>
public sealed class TextFileEditor(IFileService files)
{
    public async Task<TextFileDto> ReadAsync(string path, CancellationToken cancellationToken)
    {
        return TextFileCodec.Decode(path, await files.ReadTextBytesAsync(path, cancellationToken));
    }

    public async Task<TextFileDto?> SaveAsync(string path, SaveTextFileRequest request, CancellationToken cancellationToken)
    {
        var bytes = TextFileCodec.Encode(request.Content, request.Encoding, request.Bom);
        if (!await files.WriteFileIfMatchAsync(path, bytes, request.ExpectedVersion, cancellationToken)) return null;
        return TextFileCodec.Decode(path, bytes);
    }

    public async Task<TextFileDto> CreateAsync(string path, CreateTextFileRequest request, CancellationToken cancellationToken)
    {
        var bytes = TextFileCodec.Encode(request.Content, request.Encoding, request.Bom);
        if (!await EditorFileCreation.TryCreateAsync(files, path, bytes, "text", cancellationToken))
            throw new IOException("Destination already exists.");
        return TextFileCodec.Decode(path, bytes);
    }
}
