using System.Text;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static void Syntax()
    {
        var input = Encoding.UTF8.GetBytes("# 首行 { }\r\nhttp {\r\n  server { listen [::]:443 ssl; # ignored }\r\n"
            + "    server_name \"中文.example\" 'other'; set $v $" + "{host};\r\n"
            + "    location / { custom 'x;{#}' \"a\\\"b\"; return 301 https://$host/abc#123; }\r\n  }\r\n}\r\n");
        var snapshot = NginxSyntax.Parse(input, default);
        var http = snapshot.Directives.Single();
        var server = http.Block!.Single();
        var fields = server.Block!;
        TestAssert.Assert(Encoding.UTF8.GetString(snapshot.Source.Span[server.Name.Start..server.End])
            .StartsWith("server { listen [::]:443 ssl; # ignored }\r\n", StringComparison.Ordinal)
            && input[server.End - 1] == '}' && input[http.Delimiter] == '{', "Byte spans preserve UTF-8 comments and CRLF.");
        var domain = fields[1].Arguments[0];
        TestAssert.Assert(domain.Quoted && !domain.Escaped && domain.Value == "中文.example"
            && Encoding.UTF8.GetString(input[domain.Start..domain.End]) == "\"中文.example\""
            && !fields[2].Arguments[1].IsLiteral, "Quoted names retain their delimiters and variables remain separate.");
        var nested = fields[3].Block!;
        TestAssert.Assert(nested[0].Arguments[0].Value == "x;{#}" && nested[0].Arguments[1] is { Escaped: true, Value: "a\"b" }
            && nested[1].Arguments[1].Value.EndsWith("#123", StringComparison.Ordinal),
            "Unknown directives and quoted punctuation retain their scope.");
        foreach (var invalid in new[] { "}", "http {", "http { server { x y } }", "x 'missing;", "a \"x\"bad;", ";\n",
                     "abc\0d;", "a \\", string.Concat(Enumerable.Repeat("x {", 65)) + new string('}', 65) })
        {
            try { NginxSyntax.Parse(Encoding.UTF8.GetBytes(invalid), default); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Invalid Nginx structure was accepted.");
        }
        try { NginxSyntax.Parse(new byte[] { 35, 255 }, default); throw new Exception("Invalid UTF-8 was accepted."); }
        catch (InvalidDataException) { }
        try { NginxSyntax.Parse(input, new CancellationToken(true)); throw new Exception("Cancellation ignored."); }
        catch (OperationCanceledException) { }
    }
}
