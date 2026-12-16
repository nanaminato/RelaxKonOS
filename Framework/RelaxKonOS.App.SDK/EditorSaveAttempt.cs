using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.AppSDK;

public enum EditorSaveOutcome { Saved, VerifiedContent, Conflict, Rejected, Unconfirmed, Superseded }

public sealed record EditorSaveResult(EditorSaveOutcome Outcome, string? Version = null, Exception? Error = null);

/// <summary>One conditional submission. A transport may own its buffer, never our verification snapshot.</summary>
public sealed class EditorSaveAttempt
{
    private readonly byte[] _bytes;
    private readonly string _path;
    private readonly string? _expected;
    private int _started;

    public EditorSaveAttempt(string path, byte[] content, string? expectedVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (expectedVersion is not null && (expectedVersion.Length != 64 || !expectedVersion.All(Uri.IsHexDigit)))
            throw new ArgumentException("Invalid editor baseline.", nameof(expectedVersion));
        _path = path;
        _bytes = content.ToArray();
        _expected = expectedVersion;
    }

    public async Task<EditorSaveResult> SubmitAsync(IEditorFileWriter writer,
        Func<string, CancellationToken, Task<byte[]?>> read, Func<bool> current, CancellationToken lifetime)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("Editor save already submitted.");
        bool Valid() => !lifetime.IsCancellationRequested && current();
        var digest = GitTextFileWrite.Version(_bytes);
        if (!Valid()) return new(EditorSaveOutcome.Superseded);
        try
        {
            var receipt = await writer.WriteEditorFileAsync(_path, _bytes.ToArray(), _expected, lifetime);
            if (!Valid()) return new(EditorSaveOutcome.Superseded);
            if (receipt == digest) return new(EditorSaveOutcome.Saved, digest);
        }
        catch (EditorWriteConflictException)
        {
            return new(Valid() ? EditorSaveOutcome.Conflict : EditorSaveOutcome.Superseded);
        }
        catch (Exception error) when (!EditorWriteVerification.IsUnconfirmed(error))
        {
            return Valid() ? new(EditorSaveOutcome.Rejected, Error: error) : new(EditorSaveOutcome.Superseded);
        }
        catch (Exception) { /* Lost reply. Verify once below, just as for an inconsistent receipt. */ }

        if (!Valid()) return new(EditorSaveOutcome.Superseded);
        var matches = await EditorWriteVerification.MatchesAsync(_path, _bytes, read, lifetime);
        if (!Valid()) return new(EditorSaveOutcome.Superseded);
        return matches ? new(EditorSaveOutcome.VerifiedContent, digest) : new(EditorSaveOutcome.Unconfirmed);
    }
}
