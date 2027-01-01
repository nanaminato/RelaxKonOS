using System.Text.RegularExpressions;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Server.FileServices;

internal static partial class SmbValidators
{
    internal static bool ValidCreationName(string? name) =>
        name is { Length: > 0 and <= 80 } && name.Trim() == name && !name.EndsWith('.') &&
        ShareName().IsMatch(name) && !IsInjection(name);

    internal static bool ValidCreationLocation(ShareCreationLocation location) =>
        ValidCreationName(location.Name) && location.Path is { Length: > 0 and <= 4096 } path &&
        Path.IsPathFullyQualified(path) && !IsInjection(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    public static bool IsValidUsername(string? value) => value is { Length: > 0 and <= 64 } && UnixUser().IsMatch(value) && !IsInjection(value);
    public static bool IsValidPassword(string? value) => value is { Length: >= 12 and <= 1024 } && !value.Any(char.IsControl);
    private static bool IsInjection(string? value) => value is not null && (value.Any(char.IsControl) || value.Contains("[global]", StringComparison.OrdinalIgnoreCase)
        || value.Contains("include", StringComparison.OrdinalIgnoreCase) || value.Contains('=') || value.StartsWith('-'));
    [GeneratedRegex("^[\\p{L}\\p{N}][\\p{L}\\p{N}\\p{M}._ -]{0,79}$")] private static partial Regex ShareName();
    [GeneratedRegex("^[a-z_][a-z0-9_-]{0,63}$")] private static partial Regex UnixUser();
}
