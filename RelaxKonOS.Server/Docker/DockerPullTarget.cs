using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// Always send an explicit tag or digest. Empty tag means *all* tags to the Engine.
internal sealed record DockerPullTarget(string Repository, string Selector)
{
    private static readonly Regex Component = new(@"^[a-z0-9]+(?:(?:[._]|__|-+)[a-z0-9]+)*$",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    internal bool Digest => DockerImageRemoval.FullId(Selector);
    internal string Reference => Repository + (Digest ? "@" : ":") + Selector;
    internal string RequestPath => "images/create?fromImage=" + Uri.EscapeDataString(Repository) +
        "&tag=" + Uri.EscapeDataString(Selector);

    internal static DockerPullTarget? Parse(string? input)
    {
        if (!DockerImageReference.IsValid(input)) return null;
        var name = input!;
        var colon = name.LastIndexOf(':');
        var selector = "latest";
        if (name.Contains('@'))
        {
            selector = name[^71..];
            name = name[..^72];
        }
        else if (colon > name.LastIndexOf('/'))
        {
            selector = name[(colon + 1)..];
            name = name[..colon];
            if (selector.Length is 0 or > 128 || selector[0] is '.' or '-' ||
                selector.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))) return null;
        }
        if (name.Length == 64 && name.All(char.IsAsciiHexDigitLower) || name == "sha256" && selector.Length == 64)
            return null;
        var slash = name.IndexOf('/');
        if (slash >= 0)
        {
            var first = name[..slash];
            var rest = name[(slash + 1)..];
            if (first is "docker.io" or "index.docker.io")
            {
                name = rest.Contains('/') ? rest : "library/" + rest;
            }
            else if (first.Contains('.') || first.Contains(':') || first == "localhost")
            {
                var host = first.Split(':');
                if (host.Length > 2 || host.Length == 2 &&
                    (!ushort.TryParse(host[1], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                     port == 0 || host[1][0] == '0')) return null;
                if (host[0].Split('.').Any(label => label.Length is 0 or > 63 || label[0] == '-' ||
                    label[^1] == '-' || label.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))))
                    return null;
                if (!rest.Split('/').All(part => Component.IsMatch(part))) return null;
                return new(name, selector);
            }
        }
        else name = "library/" + name;
        return name.Split('/').All(part => Component.IsMatch(part)) && name.Length + 10 <= 255
            ? new("docker.io/" + name, selector) : null;
    }

    // Engine HTTP 200 starts a progress stream. Errors may arrive after successful layer downloads.
    // Keep raw diagnostics, paths and registry responses out of the durable receipt.
    internal async Task<DockerDispatch> ReadAcknowledgementAsync(Stream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 8192, leaveOpen: true);
        var buffer = new char[8192];
        var line = new StringBuilder();
        string? digest = null;
        var total = 0;
        var finished = false;
        var rejected = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) != 0)
        {
            if ((total += count) > 32 * 1024 * 1024) throw new InvalidDataException();
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (line.Length >= 65536) throw new InvalidDataException();
                    line.Append(buffer[i]);
                    continue;
                }
                using var doc = JsonDocument.Parse(line.ToString(),
                    new JsonDocumentOptions { MaxDepth = 12, AllowDuplicateProperties = false });
                line.Clear();
                var row = doc.RootElement;
                if (finished || row.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                if (row.TryGetProperty("error", out var error))
                {
                    // Engine may finish an HTTP 200 response with a failure. Require an
                    // unambiguous terminal frame and EOF before treating it as a refusal.
                    if (digest != null || row.GetPropertyCount() != 2 || error.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(error.GetString()) || !row.TryGetProperty("errorDetail", out var detail) ||
                        detail.ValueKind != JsonValueKind.Object || detail.GetPropertyCount() != 1 ||
                        !detail.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.String ||
                        !message.ValueEquals(error.GetString())) throw new InvalidDataException();
                    finished = rejected = true;
                    continue;
                }
                if (row.TryGetProperty("errorDetail", out _) || !row.TryGetProperty("status", out var field) ||
                    field.ValueKind != JsonValueKind.String || field.GetString() is not { Length: > 0 } status)
                    throw new InvalidDataException();
                if (status.StartsWith("Digest: ", StringComparison.Ordinal))
                {
                    if (digest != null || !DockerImageRemoval.FullId(status[8..])) throw new InvalidDataException();
                    digest = status[8..];
                }
                if (status.StartsWith("Status: ", StringComparison.Ordinal))
                {
                    const string downloaded = "Status: Downloaded newer image for ";
                    const string current = "Status: Image is up to date for ";
                    var name = status.StartsWith(downloaded, StringComparison.Ordinal) ? status[downloaded.Length..] :
                        status.StartsWith(current, StringComparison.Ordinal) ? status[current.Length..] : null;
                    if (digest == null || Parse(name) != this) throw new InvalidDataException();
                    finished = true;
                }
            }
        }
        if (line.Length != 0 || !finished) throw new InvalidDataException();
        if (rejected) return new(HttpStatusCode.Conflict);
        if (digest == null || Digest && digest != Selector) throw new InvalidDataException();
        return new(HttpStatusCode.OK, digest);
    }
}
