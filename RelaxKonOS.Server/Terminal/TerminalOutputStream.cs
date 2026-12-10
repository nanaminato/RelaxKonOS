using RelaxKonOS.Protocol.UserExecution;

namespace RelaxKonOS.Server.Terminal;

internal static class TerminalOutputStream
{
    internal static async Task<int> ReadAsync(Stream stream, Action<byte[], int> output)
    {
        while (await UserTerminalStreamProtocol.ReadAsync(stream) is { } frame)
        {
            switch (frame.Kind)
            {
                case UserTerminalFrameKind.Output:
                    output(frame.Input!, frame.Input!.Length);
                    break;
                case UserTerminalFrameKind.Exited:
                    return frame.ExitCode;
                case UserTerminalFrameKind.TreeFaulted:
                    throw new IOException("terminal.process_tree_cleanup_unknown");
                default:
                    throw new InvalidDataException("Unexpected Helper terminal response frame.");
            }
        }
        throw new IOException("terminal.exit_confirmation_missing");
    }
}
