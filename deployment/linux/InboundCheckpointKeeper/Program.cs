using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;

// The recovery operator supplies a digest over the trusted export through
// a separate channel. An older, internally consistent database must not
// silently become authoritative if restored during this recovery window.
if (!OperatingSystem.IsLinux() || args.Length != 7 ||
    !Address(args[0], out var listen) || !ushort.TryParse(args[1], out var port) ||
    !Address(args[2], out var peer) || !Guid.TryParseExact(args[3], "D", out var instance) ||
    instance == Guid.Empty || args[3] != instance.ToString("D") ||
    args.Skip(4).Any(path => !Path.IsPathFullyQualified(path)) || !Console.IsInputRedirected)
    return 64;

try
{
    // Canonical installation ID, 19 decimal digits and the digest of the exact export.
    var receipt = new byte[123];
    if (await Console.OpenStandardInput().ReadAtLeastAsync(receipt, receipt.Length, false) != 122 ||
        receipt[121] != '\n' || receipt[36] != ' ' || receipt[56] != ' ' ||
        !receipt.AsSpan(0, 36).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(instance.ToString("D"))) ||
        !long.TryParse(receipt.AsSpan(37, 19), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var revision) || revision <= 0 ||
        receipt.Skip(37).Take(19).Any(b => !char.IsAsciiDigit((char)b)) ||
        receipt.Skip(57).Take(64).Any(b => !char.IsAsciiHexDigitLower((char)b))) return 64;
    var trusted = Convert.FromHexString(receipt.AsSpan(57, 64));
    var route = $"/v1/inbound/{instance:D}/latest";
    var database = args[4];
    using var certificate = X509Certificate2.CreateFromPemFile(args[5], args[6]);
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
        options.Limits.MaxConcurrentConnections = 16;
        options.Limits.MaxRequestHeadersTotalSize = 8192;
        options.Limits.MaxRequestBodySize = 0;
        options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
        options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(5);
        options.Listen(listen, port, endpoint =>
        {
            endpoint.Protocols = HttpProtocols.Http1;
            endpoint.Use(next => connection =>
            {
                if (connection.RemoteEndPoint is IPEndPoint remote && remote.Address.Equals(peer))
                    return next(connection);
                connection.Abort();
                return Task.CompletedTask;
            });
            endpoint.UseHttps(certificate);
        });
    });
    await using var app = builder.Build();
    using var slots = new SemaphoreSlim(4);
    app.Run(async context =>
    {
        const string header = "X-RelaxKonOS-Challenge";
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers.Connection = "close";
        var nonce = request.Headers[header].ToString();
        if (request.Method != "GET" || context.Features.Get<IHttpRequestFeature>()?.RawTarget != route ||
            request.ContentLength != null || request.Headers.ContainsKey("Transfer-Encoding") ||
            request.Headers.ContainsKey("Authorization") || request.Headers.ContainsKey("Cookie") ||
            nonce.Length != 64 || !nonce.All(char.IsAsciiHexDigitUpper))
        {
            response.StatusCode = 400;
            return;
        }

        // No request input selects a file, instance, command, or certificate.
        response.StatusCode = 503;
        if (!slots.Wait(0)) return;
        try
        {
            var value = await ReadLatestAsync(database, instance, revision, context.RequestAborted);
            if (value == null || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(value), trusted))
            {
                Console.WriteLine("registry refused");
                return;
            }
            response.StatusCode = 200;
            response.ContentType = "application/octet-stream";
            response.ContentLength = value.Length;
            response.Headers[header] = nonce;
            await response.Body.WriteAsync(value, context.RequestAborted);
            Console.WriteLine("registry served");
        }
        finally { slots.Release(); }
    });
    await app.StartAsync();
    Console.WriteLine("ready " + new Uri(app.Urls.Single()).Port);
    await app.WaitForShutdownAsync();
    return 0;
}
catch (Exception) { return 66; }

static bool Address(string input, out IPAddress address) =>
    IPAddress.TryParse(input, out address!) && address.AddressFamily == AddressFamily.InterNetwork &&
    address.ToString() == input && address.GetAddressBytes()[0] is > 0 and < 224;

static async Task<byte[]?> ReadLatestAsync(string database, Guid instance, long revision, CancellationToken cancellation)
{
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
    timeout.CancelAfter(TimeSpan.FromSeconds(7));
    var start = new ProcessStartInfo("/usr/bin/python3")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = true,
        ArgumentList = { "-IB", Path.Join(AppContext.BaseDirectory, "inbound_checkpoint_registry.py"),
            "at-head", database, instance.ToString("D") }
    };
    start.Environment.Clear();
    using var read = new Process { StartInfo = start };
    if (!read.Start()) return null;
    try
    {
        await read.StandardInput.WriteLineAsync(revision.ToString("D19", System.Globalization.CultureInfo.InvariantCulture));
        read.StandardInput.Close();
        var output = new byte[79];
        var count = await read.StandardOutput.BaseStream.ReadAtLeastAsync(output, output.Length, false, timeout.Token);
        if (count != 78 || output[77] != '\n') return null;
        await read.WaitForExitAsync(timeout.Token);
        return read.ExitCode == 0 && read.StandardError.BaseStream.ReadByte() == -1 ? output[..78] : null;
    }
    catch (OperationCanceledException) { return null; }
    finally
    {
        if (!read.HasExited)
        {
            read.Kill();
            await read.WaitForExitAsync();
        }
    }
}
