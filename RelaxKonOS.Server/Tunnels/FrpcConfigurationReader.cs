using RelaxKonOS.Protocol.Privileged;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.Server.Tunnels;

// Closed subset emitted by FrpTomlGenerator. No evaluation, file resolution, secret recovery or network I/O.
// A gap invalidates the entire projection. Even a complete projection says nothing about the loaded version.
internal static class FrpcConfigurationReader
{
    private static readonly UTF8Encoding Strict = new(false, true);

    internal static string ServerReference(ReadOnlySpan<byte> scopeKey, string host) =>
        Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(scopeKey, Strict.GetBytes("frpc/server/v1/" + host)));

    internal static FrpcConfiguration? Read(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> scopeKey)
    {
        if (bytes.Length is 0 or > 1048576 || scopeKey.Length != 32) return null;
        string text;
        try { text = Strict.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
        if (text.Contains("{{") || text.Contains("${") || text.Contains('\0')) return null;
        var lines = new Queue<string>();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.Length > 8192 || raw.Contains('\r') || lines.Count >= 8192) return null;
            var line = raw.Trim(' ', '\t');
            if (line.Length != 0 && !line.StartsWith('#')) lines.Enqueue(line);
        }
        // Only exact layouts produced by the module or Helper qualify for replacement.
        // Comments and nonstandard spacing remain observable, but must not be lost.
        var compact = string.Join(Environment.NewLine, lines) + Environment.NewLine;
        var spaced = compact.Replace(Environment.NewLine + "[[proxies]]" + Environment.NewLine,
            Environment.NewLine + Environment.NewLine + "[[proxies]]" + Environment.NewLine, StringComparison.Ordinal);
        var writerLayout = text == compact || text == spaced;
        bool Consume(string literal)
        {
            if (!lines.TryPeek(out var next) || next != literal) return false;
            lines.Dequeue();
            return true;
        }
        string Value(string key)
        {
            if (!lines.TryDequeue(out var line) || !line.StartsWith(key + " = ", StringComparison.Ordinal))
                throw new FormatException();
            return line[(key.Length + 3)..];
        }
        int Port(string key)
        {
            var raw = Value(key);
            if (raw.Length is 0 or > 5 || raw[0] == '0' || !raw.All(char.IsAsciiDigit) ||
                !int.TryParse(raw, out var port) || port > 65535) throw new FormatException();
            return port;
        }
        try
        {
            var host = Quoted(Value("serverAddr"));
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown) return null;
            var port = Port("serverPort");
            var token = Consume("[auth]");
            if (token)
            {
                if (!Consume("method = \"token\"")) return null;
                _ = Quoted(Value("token"));
            }
            var tls = TunnelTlsMode.Default;
            if (Consume("[transport.tls]"))
            {
                if (Consume("enable = true")) tls = TunnelTlsMode.Force;
                else if (Consume("enable = false")) tls = TunnelTlsMode.Disable;
                else return null;
            }
            var proxies = new List<FrpcProxy>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            while (lines.Count != 0)
            {
                if (proxies.Count >= 512 || !Consume("[[proxies]]")) return null;
                var name = Quoted(Value("name"));
                if (name.Length > 128 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ||
                    !names.Add(name)) return null;
                var protocol = Quoted(Value("type")) switch
                {
                    "tcp" => TunnelProtocol.Tcp, "udp" => TunnelProtocol.Udp,
                    "http" => TunnelProtocol.Http, "https" => TunnelProtocol.Https,
                    _ => throw new FormatException()
                };
                if (Uri.CheckHostName(Quoted(Value("localIP"))) == UriHostNameType.Unknown) return null;
                var local = Port("localPort");
                int? remote = null;
                if (protocol is TunnelProtocol.Tcp or TunnelProtocol.Udp) remote = Port("remotePort");
                else
                {
                    var domains = Value("customDomains");
                    if (!domains.StartsWith('[') || !domains.EndsWith(']') ||
                        Uri.CheckHostName(Quoted(domains[1..^1])) != UriHostNameType.Dns) return null;
                }
                if (Consume("[proxies.transport]"))
                {
                    var encrypted = Consume("useEncryption = true");
                    if (!Consume("useCompression = true") && !encrypted) return null;
                }
                proxies.Add(new(name, protocol, local, remote));
            }
            var serverRef = ServerReference(scopeKey, host);
            return new(serverRef, port, token, proxies.AsReadOnly(), writerLayout, tls);
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    private static string Quoted(string raw)
    {
        if (raw.Length < 3 || raw[0] != '"' || raw[^1] != '"' || raw.Any(char.IsControl))
            throw new FormatException();
        // Only the escapes produced by the built-in writer are shared with JSON.
        for (var i = 1; i < raw.Length - 1; i++)
        {
            if (raw[i] == '"' || raw[i] == '\\' && raw[++i] is not ('\\' or '"' or 'r' or 'n'))
                throw new FormatException();
        }
        var value = JsonSerializer.Deserialize<string>(raw);
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) throw new FormatException();
        return value;
    }
}
