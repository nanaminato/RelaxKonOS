using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.ServerModule.Firewall;

internal sealed class LinuxUfwFirewallService(IFirewallHostOperations transport) : IUfwObservation
{
    private static readonly Regex Heading = Pattern(@"^To\s+Action\s+From$");
    private static readonly Regex Separator = Pattern(@"^--\s+------\s+----$");
    private static readonly Regex Physical = Pattern(
        @"^\[\s*(?<id>[0-9]{1,6})\]\s+(?<to>.+?)\s+(?<action>ALLOW|DENY|REJECT|LIMIT)\s+(?<dir>IN|OUT|FWD)\s+(?<from>.+)$");
    private static readonly Regex Defaults = Pattern(
        @"^Default:\s+(?<in>allow|deny|reject)\s+\(incoming\),\s+(?<out>allow|deny|reject)\s+\(outgoing\)(?:,\s+(?:allow|deny|reject|disabled)\s+\(routed\))?$");
    private static readonly Regex Interface = Pattern(@"^[a-zA-Z0-9_.:-]{1,15}$");
    private static readonly Regex Port = Pattern(@"^(?<ports>[0-9]{1,5}(?::[0-9]{1,5})?)(?:/(?<proto>tcp|udp))?$");
    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant |
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));

    public async Task<UfwSnapshot> ObserveUfwAsync(CancellationToken cancellationToken)
    {
        static UfwSnapshot Gap(UfwCoverage coverage) => new(coverage, null, null, null, []);
        async Task<string> Read(bool numbered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await transport.ExecuteAsync(new(FirewallHostOperation.UfwStatus,
                FirewallNumberedStatus: numbered), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!response.Success || response.OutputBase64 is not { Length: > 0 and <= 2097152 } data)
                throw new InvalidDataException();
            var output = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(data));
            if (output.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw new InvalidDataException();
            var normalized = output.Replace("\r\n", "\n");
            if (normalized.Contains('\r')) throw new InvalidDataException();
            return normalized.Trim();
        }

        try
        {
            var verbose = await Read(false);
            if (verbose == "Status: inactive") return Gap(UfwCoverage.Inactive);
            if (!verbose.StartsWith("Status: active\n", StringComparison.Ordinal)) return Gap(UfwCoverage.Unavailable);
            var numbered = await Read(true);
            if (numbered != await Read(true) || verbose != await Read(false)) return Gap(UfwCoverage.Changed);
            var lines = numbered.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length is 0 or > 16384 || lines[0] != "Status: active") return Gap(UfwCoverage.Unavailable);
            var defaults = verbose.Split('\n').Where(line => line.StartsWith("Default:", StringComparison.Ordinal)).ToArray();
            var policy = defaults.Length == 1 ? Defaults.Match(defaults[0]) : Match.Empty;
            var complete = policy.Success;
            var rows = new List<UfwPhysicalRule>();
            var start = lines.Length >= 3 && Heading.IsMatch(lines[1]) && Separator.IsMatch(lines[2]) ? 3 : 1;
            foreach (var raw in lines.Skip(start))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var comment = raw.IndexOf(" #", StringComparison.Ordinal);
                var row = raw.Length <= 4096 ? ParsePhysical(comment < 0 ? raw : raw[..comment].TrimEnd()) : null;
                if (row == null) { complete = false; continue; }
                if (row.DisplayNumber != rows.Count + 1) complete = false;
                rows.Add(row);
            }
            // Preserve both families and every duplicate. Comments affect freshness, never identity.
            static UfwPhysicalRule Key(UfwPhysicalRule r) => r with { DisplayNumber = 0 };
            var duplicates = rows.GroupBy(Key).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            var evidence = complete
                ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(verbose + "\0" + numbered))) : null;
            return new(complete ? UfwCoverage.Complete : UfwCoverage.Partial,
                policy.Success ? policy.Groups["in"].Value : null, policy.Success ? policy.Groups["out"].Value : null,
                evidence, rows.Select(r => r with { Ambiguous = duplicates.Contains(Key(r)) }).ToArray());
        }
        catch (Exception e) when (e is FormatException or DecoderFallbackException or InvalidDataException or
            IOException or TimeoutException or RegexMatchTimeoutException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Gap(UfwCoverage.Unavailable);
        }
    }

    private static UfwPhysicalRule? ParsePhysical(string line)
    {
        var match = Physical.Match(line);
        if (!match.Success || !int.TryParse(match.Groups["id"].Value, out var number) || number <= 0) return null;
        var to = match.Groups["to"].Value.Trim();
        var from = match.Groups["from"].Value.Trim();
        var v6 = to.Contains("(v6)", StringComparison.Ordinal) || from.Contains("(v6)", StringComparison.Ordinal)
            || from.Split(' ')[0].Count(c => c == ':') >= 2 || to.Split(' ')[0].Count(c => c == ':') >= 2;
        if (!SplitInterface(ref to, out var destinationInterface) || !SplitInterface(ref from, out var sourceInterface)) return null;
        var parts = to.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 2) return null;
        var ports = Port.Match(parts[^1]);
        var destination = ports.Success ? parts.Length == 1 ? "Anywhere" : parts[0] : to;
        if (!Address(destination, v6) || !Address(from, v6)) return null;
        var port = ports.Success ? ports.Groups["ports"].Value : "any";
        if (ports.Success && !RelaxKonOS.Protocol.Firewall.WindowsFirewallValidation.IsPort(port)) return null;
        if (ports.Success) port = string.Join(':', port.Split(':').Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture)));
        return new(number, match.Groups["action"].Value.ToLowerInvariant(), match.Groups["dir"].Value.ToLowerInvariant(),
            v6 ? "IPv6" : "IPv4", Canonical(from), Canonical(destination), port,
            ports.Groups["proto"].Success ? ports.Groups["proto"].Value : "any", sourceInterface, destinationInterface, false);
    }

    private static bool SplitInterface(ref string value, out string? name)
    {
        if (value.EndsWith(" (v6)", StringComparison.Ordinal)) value = value[..^5].TrimEnd();
        var pieces = value.Split(" on ", StringSplitOptions.TrimEntries);
        value = pieces[0];
        if (value.EndsWith(" (v6)", StringComparison.Ordinal)) value = value[..^5].TrimEnd();
        name = pieces.Length == 2 ? pieces[1] : null;
        return pieces.Length <= 2 && (name == null || Interface.IsMatch(name));
    }

    private static string Canonical(string value)
    {
        if (value == "Anywhere") return value;
        var parts = value.Split('/');
        var ip = IPAddress.Parse(parts[0]);
        if (parts.Length == 1) return ip.ToString();
        var prefix = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        var bytes = ip.GetAddressBytes();
        if (prefix == 0) return "Anywhere";
        if (prefix == bytes.Length * 8) return ip.ToString();
        for (int i = prefix; i < bytes.Length * 8; i++) bytes[i / 8] &= (byte)~(128 >> (i % 8));
        return new IPAddress(bytes) + "/" + prefix;
    }

    private static bool Address(string text, bool v6)
    {
        if (text == "Anywhere") return true;
        var parts = text.Split('/');
        if (parts.Length > 2 || parts[0].Contains('%') || !IPAddress.TryParse(parts[0], out var ip) ||
            ip.AddressFamily != (v6 ? System.Net.Sockets.AddressFamily.InterNetworkV6 : System.Net.Sockets.AddressFamily.InterNetwork) ||
            !v6 && ip.ToString() != parts[0]) return false;
        return parts.Length == 1 || parts[1].All(char.IsAsciiDigit) && int.TryParse(parts[1], out var prefix) &&
            prefix <= (v6 ? 128 : 32);
    }
}
