namespace RelaxKonOS.AppSDK;

/// <summary>Check an interrupted editor write against the original target without resubmitting it.</summary>
public static class EditorWriteVerification
{
    public static bool IsUnconfirmed(Exception error) =>
        error is not EditorWriteConflictException && error is IOException or TimeoutException
            or OperationCanceledException or System.Net.Http.HttpRequestException { StatusCode: null };

    public static async Task<bool> MatchesAsync(string path, byte[] submitted,
        Func<string, CancellationToken, Task<byte[]?>>? read, CancellationToken closed)
    {
        if (read is null || closed.IsCancellationRequested) return false;
        try
        {
            var observed = await read(path, closed);
            return !closed.IsCancellationRequested && observed is not null && submitted.AsSpan().SequenceEqual(observed);
        }
        catch (Exception)
        {
            // A missing read grant or a second transport failure cannot establish the write outcome.
            return false;
        }
    }
}
