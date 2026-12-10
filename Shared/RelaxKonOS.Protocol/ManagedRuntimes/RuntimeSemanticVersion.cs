using System.Globalization;
using System.Numerics;

namespace RelaxKonOS.Protocol.ManagedRuntimes;

/// <summary>Strict SemVer precedence, only for adapters that explicitly use this version scheme.</summary>
public sealed class RuntimeSemanticVersion : IComparable<RuntimeSemanticVersion>
{
    private readonly BigInteger[] _core;
    private readonly string[] _prerelease;
    public string Normalized { get; }
    public bool IsPrerelease => _prerelease.Length != 0;
    private RuntimeSemanticVersion(string value, BigInteger[] core, string[] prerelease)
    { Normalized = value; this._core = core; this._prerelease = prerelease; }

    public static bool TryParse(string? value, out RuntimeSemanticVersion version)
    {
        version = null!;
        if (value is not { Length: > 0 and <= 128 }) return false;
        var metadata = value.Split('+');
        if (metadata.Length > 2 || metadata.Length == 2 && !Identifiers(metadata[1], numericLeadingZeroAllowed: true)) return false;
        var dash = metadata[0].IndexOf('-');
        var numbers = (dash < 0 ? metadata[0] : metadata[0][..dash]).Split('.');
        if (numbers.Length != 3 || numbers.Any(n => !Number(n))) return false;
        var preview = dash < 0 ? [] : metadata[0][(dash + 1)..].Split('.');
        if (dash >= 0 && !Identifiers(metadata[0][(dash + 1)..], numericLeadingZeroAllowed: false)) return false;
        version = new RuntimeSemanticVersion(value, numbers.Select(n => BigInteger.Parse(n, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray(), preview);
        return true;
    }

    public int CompareTo(RuntimeSemanticVersion? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < 3; i++) { var result = _core[i].CompareTo(other._core[i]); if (result != 0) return result; }
        if (_prerelease.Length == 0 || other._prerelease.Length == 0)
            return (_prerelease.Length == 0).CompareTo(other._prerelease.Length == 0);
        for (var i = 0; i < Math.Min(_prerelease.Length, other._prerelease.Length); i++)
        {
            var left = _prerelease[i]; var right = other._prerelease[i];
            var leftNumber = left.All(char.IsAsciiDigit); var rightNumber = right.All(char.IsAsciiDigit);
            var result = leftNumber && rightNumber ? BigInteger.Parse(left, CultureInfo.InvariantCulture).CompareTo(BigInteger.Parse(right, CultureInfo.InvariantCulture))
                : leftNumber != rightNumber ? rightNumber.CompareTo(leftNumber) : string.CompareOrdinal(left, right);
            if (result != 0) return result;
        }
        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    private static bool Number(string value) => value.Length > 0 && value.All(char.IsAsciiDigit) && (value.Length == 1 || value[0] != '0');
    private static bool Identifiers(string value, bool numericLeadingZeroAllowed) => value.Split('.').All(part => part.Length > 0
        && part.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && (numericLeadingZeroAllowed || !part.All(char.IsAsciiDigit) || Number(part)));
}
