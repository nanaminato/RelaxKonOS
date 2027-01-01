using System.Runtime.Versioning;
using Microsoft.Win32;

namespace RelaxKonOS.Server.Startup;

// Both SCM processes must consult the same machine policy. Never select a
// registry key by restored instance ID, or a rollback could opt out of checks.
internal static class WindowsInboundRecovery
{
    private const string Policy = "InboundRecovery";

    internal sealed record Source(Guid Instance, string? Checkpoint, string? Url, string? Pin, string? Authority);

    [SupportedOSPlatform("windows")]
    internal static Source? Read() =>
        Parse(WindowsMachinePolicy.Read<string[]>(@"SOFTWARE\RelaxKonOS", Policy, RegistryValueKind.MultiString));

    internal static Source? Parse(string[]? rows)
    {
        if (rows is null) return null;
        if (rows.Length is < 2 or > 4 ||
            !Guid.TryParseExact(rows[0], "D", out var id) || id == Guid.Empty || rows[0] != id.ToString("D"))
            throw new InvalidDataException();

        // Fixed order prevents duplicate assignments and mixed source types.
        if (rows.Length == 2 && InboundCheckpointSource.IsReference(rows[1]))
            return new(id, rows[1], null, null, null);
        if (rows.Length >= 3 && rows[1].StartsWith("https://", StringComparison.Ordinal) &&
            rows[2].Length == 64 && rows[2].All(char.IsAsciiHexDigitUpper) &&
            (rows.Length == 3 || rows[3].Length is > 0 and <= 8192))
            return new(id, null, rows[1], rows[2], rows.ElementAtOrDefault(3));
        throw new InvalidDataException();
    }
}
