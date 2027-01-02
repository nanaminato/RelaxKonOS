using RelaxKonOS.Protocol.UserExecution;

namespace RelaxKonOS.Server.UserExecution;

/// <summary>Seekable HTTP file body backed by bounded, identity-checked reads.</summary>
public sealed class UserExecutionReadStream(long length,
    Func<long, int, CancellationToken, Task<UserExecutionFileRead>> read) : Stream
{
    private Func<CancellationToken, Task<bool>>? _canPublish;

    internal void BindObservation(Func<CancellationToken, Task<bool>> canPublish)
    {
        if (_canPublish is not null) throw new InvalidOperationException("Download already bound.");
        _canPublish = canPublish;
    }

    private async ValueTask RequireAccessAsync(CancellationToken ct)
    {
        if (_canPublish is not null && !await _canPublish(ct))
            throw new IOException("File observation ended.");
    }

    private long _position;
    private bool _disposed;
    private byte[] _buffered = [];
    private long _bufferedOffset;
    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }
    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.Length == 0 || _position >= length) return 0;
        cancellationToken.ThrowIfCancellationRequested();
        // ASP.NET can consume one provider chunk across several response writes.
        await RequireAccessAsync(cancellationToken);
        if (_buffered.Length == 0 || _position < _bufferedOffset || _position >= _bufferedOffset + _buffered.Length)
        {
            var count = (int)Math.Min(UserExecutionFileReads.MaximumChunkBytes, length - _position);
            var chunk = await read(_position, count, cancellationToken);
            await RequireAccessAsync(cancellationToken);
            var bytes = Convert.FromBase64String(chunk.ContentBase64);
            if (chunk.Length != length || bytes.Length != count)
                throw new IOException("File changed during download.");
            _buffered = bytes;
            _bufferedOffset = _position;
        }
        var start = (int)(_position - _bufferedOffset);
        var copied = Math.Min(buffer.Length, _buffered.Length - start);
        _buffered.AsMemory(start, copied).CopyTo(buffer);
        _position += copied;
        return copied;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0) throw new IOException("Invalid file position.");
        return _position = target;
    }
    protected override void Dispose(bool disposing) { _disposed = true; _canPublish = null; _buffered = []; base.Dispose(disposing); }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
