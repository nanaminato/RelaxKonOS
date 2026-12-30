using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RelaxKonOS.Server.ProxyServer;

namespace RelaxKonOS.Server.Startup;

// This origin is provisioned by the recovery operator outside of restored
// application settings. Never send local ledger bytes or the local reference.
internal static class InboundCheckpointSource
{
    private const string Challenge = "X-RelaxKonOS-Challenge";
    private static bool IsDigest(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitUpper);

    internal static bool IsReference(string? value) =>
        value != null && value.StartsWith(ProxyServerStore.CheckpointPrefix, StringComparison.Ordinal) &&
        IsDigest(value[ProxyServerStore.CheckpointPrefix.Length..]);

    private static async ValueTask<Stream> ConnectLinuxAsync(SocketsHttpConnectionContext _, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint("/run/relaxkonos-inbound-checkpoint.sock"), ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static X509Certificate2 LoadAuthority(string encoded)
    {
        if (encoded.Length is 0 or > 8192) throw new InvalidDataException();
        var der = Convert.FromBase64String(encoded);
        if (Convert.ToBase64String(der) != encoded) throw new InvalidDataException();
        var certificate = X509CertificateLoader.LoadCertificate(der);
        try
        {
            if (!certificate.RawDataMemory.Span.SequenceEqual(der) ||
                !certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) ||
                certificate.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault() is not
                    { Critical: true, CertificateAuthority: true } ||
                certificate.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault() is not { } usage ||
                !usage.KeyUsages.HasFlag(X509KeyUsageFlags.KeyCertSign))
                throw new InvalidDataException();
            return certificate;
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    internal static async Task<string> ReadAsync(string url, string pin, string? ca, Guid instance, CancellationToken ct)
    {
        // Require the operator to select the installation in the URL. A
        // restored instance ID must not be able to select another trusted row.
        if (!IsDigest(pin) || instance == Guid.Empty || url.Length > 2048 ||
            !Uri.TryCreate(url, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(source.UserInfo) || source.Port == 0 ||
            url != $"https://{source.Authority}/v1/inbound/{instance:D}/latest")
            throw new InvalidDataException();

        // Scope the operator's private CA to this one request. Do not modify
        // the service account's trust store or fall back to system roots.
        using var root = ca is null ? null : LoadAuthority(ca);
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            MaxResponseHeadersLength = 8,
            MaxResponseDrainSize = 0,
            ActivityHeadersPropagator = null,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateChainPolicy = root is null ? null : new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { root },
                    ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }, // TLS server authentication
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck
                },
                RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                    errors == SslPolicyErrors.None && cert != null &&
                    cert.GetCertHashString(HashAlgorithmName.SHA256) == pin
            }
        };
        // The installed Linux expiry worker has PrivateNetwork=yes and
        // RestrictAddressFamilies=AF_UNIX. Both processes use the same fixed
        // byte relay; TLS and the operator's pin are verified end to end.
        if (OperatingSystem.IsLinux())
            handler.ConnectCallback = ConnectLinuxAsync;
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        var challenge = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        request.Headers.Add(Challenge, challenge);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var length = ProxyServerStore.CheckpointPrefix.Length + 64 + 1;
        if (response.StatusCode != HttpStatusCode.OK || response.Headers.CacheControl?.NoStore != true ||
            !response.Headers.TryGetValues(Challenge, out var echoed) || !echoed.SequenceEqual([challenge]) ||
            response.Headers.TransferEncoding.Count != 0 || response.Content.Headers.ContentEncoding.Count != 0 ||
            response.Content.Headers.ContentLength != length ||
            response.Content.Headers.ContentType?.MediaType != "application/octet-stream")
            throw new InvalidDataException();

        await using var body = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[length];
        await body.ReadExactlyAsync(bytes, ct);
        if (bytes[^1] != '\n') throw new InvalidDataException();
        var value = Encoding.ASCII.GetString(bytes, 0, length - 1);
        return IsReference(value) ? value : throw new InvalidDataException();
    }
}
