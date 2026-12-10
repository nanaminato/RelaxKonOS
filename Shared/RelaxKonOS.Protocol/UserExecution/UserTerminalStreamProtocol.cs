using System.Buffers.Binary;

namespace RelaxKonOS.Protocol.UserExecution;

/// <summary>
/// Framing used after the initial JSON <see cref="UserExecutionRequest"/> on the dedicated
/// Helper terminal stdin stream. Keeping control frames separate from terminal bytes prevents a
/// resize from being interpreted as shell input.
/// </summary>
public static class UserTerminalStreamProtocol
{
    private const byte InputKind = 1;
    private const byte ResizeKind = 2;
    private const byte CloseKind = 3;
    private const byte OutputKind = 4;
    private const byte ExitedKind = 5;
    private const byte TreeFaultedKind = 6;

    public static void WriteTreeFaulted(Stream stream) { stream.WriteByte(TreeFaultedKind); stream.Flush(); }

    public static void WriteOutput(Stream stream, ReadOnlySpan<byte> output)
    {
        if (output.Length is <= 0 or > 65536) throw new ArgumentOutOfRangeException(nameof(output));
        Span<byte> header = stackalloc byte[5]; header[0] = OutputKind;
        BinaryPrimitives.WriteInt32BigEndian(header[1..], output.Length);
        stream.Write(header); stream.Write(output); stream.Flush();
    }

    public static async ValueTask WriteOutputAsync(Stream stream, ReadOnlyMemory<byte> output, CancellationToken cancellationToken)
    {
        if (output.Length is <= 0 or > 65536) throw new ArgumentOutOfRangeException(nameof(output));
        var header = new byte[5];
        header[0] = OutputKind;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), output.Length);
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(output, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public static void WriteExited(Stream stream, int exitCode)
    {
        Span<byte> frame = stackalloc byte[5];
        EncodeExit(frame, exitCode);
        stream.Write(frame); stream.Flush();
    }

    public static async ValueTask WriteExitedAsync(Stream stream, int exitCode, CancellationToken cancellationToken)
    {
        var frame = new byte[5];
        EncodeExit(frame, exitCode);
        await stream.WriteAsync(frame, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static void EncodeExit(Span<byte> frame, int exitCode)
    {
        frame[0] = ExitedKind;
        BinaryPrimitives.WriteInt32BigEndian(frame[1..], exitCode);
    }

    public static void WriteInput(Stream stream, ReadOnlySpan<byte> input)
    {
        if (input.Length is <= 0 or > UserExecutionProtocol.MaximumTerminalInputBytes)
            throw new ArgumentOutOfRangeException(nameof(input));
        Span<byte> header = stackalloc byte[5];
        header[0] = InputKind;
        BinaryPrimitives.WriteInt32BigEndian(header[1..], input.Length);
        stream.Write(header);
        stream.Write(input);
        stream.Flush();
    }

    public static void WriteResize(Stream stream, int columns, int rows, int widthPixels, int heightPixels)
    {
        ValidateDimensions(columns, rows, widthPixels, heightPixels);
        Span<byte> frame = stackalloc byte[17];
        frame[0] = ResizeKind;
        BinaryPrimitives.WriteInt32BigEndian(frame[1..5], columns);
        BinaryPrimitives.WriteInt32BigEndian(frame[5..9], rows);
        BinaryPrimitives.WriteInt32BigEndian(frame[9..13], widthPixels);
        BinaryPrimitives.WriteInt32BigEndian(frame[13..17], heightPixels);
        stream.Write(frame);
        stream.Flush();
    }

    public static void WriteClose(Stream stream)
    {
        stream.WriteByte(CloseKind);
        stream.Flush();
    }

    public static async ValueTask<UserTerminalFrame?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var kind = new byte[1];
        if (await stream.ReadAsync(kind, cancellationToken) == 0)
            return null;
        switch (kind[0])
        {
            case InputKind:
            {
                var lengthBytes = new byte[4];
                await stream.ReadExactlyAsync(lengthBytes, cancellationToken);
                var length = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
                if (length is <= 0 or > UserExecutionProtocol.MaximumTerminalInputBytes)
                    throw new InvalidDataException("Invalid terminal input frame length.");
                var payload = new byte[length];
                await stream.ReadExactlyAsync(payload, cancellationToken);
                return new UserTerminalFrame(UserTerminalFrameKind.Input, payload);
            }
            case ResizeKind:
            {
                var payload = new byte[16];
                await stream.ReadExactlyAsync(payload, cancellationToken);
                var columns = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, 4));
                var rows = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(4, 4));
                var widthPixels = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(8, 4));
                var heightPixels = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(12, 4));
                try { ValidateDimensions(columns, rows, widthPixels, heightPixels); }
                catch (ArgumentOutOfRangeException exception)
                { throw new InvalidDataException("Invalid terminal resize dimensions.", exception); }
                return new UserTerminalFrame(UserTerminalFrameKind.Resize, Columns: columns, Rows: rows,
                    WidthPixels: widthPixels, HeightPixels: heightPixels);
            }
            case TreeFaultedKind:
                return new UserTerminalFrame(UserTerminalFrameKind.TreeFaulted);
            case CloseKind:
                return new UserTerminalFrame(UserTerminalFrameKind.Close);
            case OutputKind:
            {
                var lengthBytes = new byte[4]; await stream.ReadExactlyAsync(lengthBytes, cancellationToken);
                var length = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
                if (length is <= 0 or > 65536) throw new InvalidDataException("Invalid terminal output frame length.");
                var output = new byte[length]; await stream.ReadExactlyAsync(output, cancellationToken);
                return new UserTerminalFrame(UserTerminalFrameKind.Output, output);
            }
            case ExitedKind:
            {
                var code = new byte[4]; await stream.ReadExactlyAsync(code, cancellationToken);
                return new UserTerminalFrame(UserTerminalFrameKind.Exited, ExitCode: BinaryPrimitives.ReadInt32BigEndian(code));
            }
            default:
                throw new InvalidDataException("Unknown terminal control frame.");
        }
    }

    public static void ValidateDimensions(int columns, int rows, int widthPixels, int heightPixels)
    {
        if (columns is < 1 or > 1000 || rows is < 1 or > 1000
            || widthPixels is < 0 or > 100_000 || heightPixels is < 0 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(columns), "Invalid terminal dimensions.");
    }
}

public enum UserTerminalFrameKind
{
    Input,
    Resize,
    Close,
    Output,
    Exited,
    TreeFaulted,
}

public sealed record UserTerminalFrame(
    UserTerminalFrameKind Kind,
    byte[]? Input = null,
    int Columns = 0,
    int Rows = 0,
    int WidthPixels = 0,
    int HeightPixels = 0,
    int ExitCode = 0);
