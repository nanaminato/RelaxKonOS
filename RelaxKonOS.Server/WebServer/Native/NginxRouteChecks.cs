using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RelaxKonOS.Server.WebServer.Native;

// Issued by the execution authority for owned local listeners only. No HTTP request
// supplies origins, arbitrary URLs, redirects or expected verification material.
internal sealed record NginxRouteMarker(int Status, string BodyHash, string? CertificateHash);
internal sealed record NginxRouteCheck(string Host, int Port, string Path, string Address, bool Control,
    NginxRouteMarker Before, NginxRouteMarker After, bool CertificateOnly = false);

internal static class NginxRouteChecks
{
    private const int Limit = 64 * 1024;

    internal static bool Valid(IReadOnlyList<NginxRouteCheck> checks)
    {
        static bool Digest(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
        static bool Marker(NginxRouteMarker m) => m.Status is 200 or 404 or 410 && Digest(m.BodyHash)
            && (m.CertificateHash == null || Digest(m.CertificateHash));
        return checks.Count is >= 1 and <= 32 && checks.Any(c => !c.Control)
            && NginxListener.AllowedAddress(checks[0].Address) && checks.All(c => c.Address == checks[0].Address)
            && checks.DistinctBy(c => (c.Host, c.Port, c.Path, c.Address, Tls: c.Before.CertificateHash != null)).Count() == checks.Count
            && checks.All(c => c.Port is >= 1 and <= 65535 && c.Host == c.Host.ToLowerInvariant()
                && c.Host.All(char.IsAscii) && Uri.CheckHostName(c.Host) == UriHostNameType.Dns
                && NginxFieldValidation.IsValidServerName(c.Host)
                && c.Path is { Length: > 0 and <= 1024 } && c.Path[0] == '/'
                && c.Path.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '/' or '.' or '-' or '_')
                && !c.Path.Contains("//") && !c.Path.Split('/').Any(s => s is "." or "..")
                && Marker(c.Before) && Marker(c.After)
                && (c.Before.CertificateHash == null) == (c.After.CertificateHash == null)
                && (c.CertificateOnly
                    ? !c.Control && c.Before.CertificateHash != null && c.Before.CertificateHash != c.After.CertificateHash
                        && c.Before.Status == c.After.Status && c.Before.BodyHash == c.After.BodyHash
                    : c.Control ? c.Before == c.After : c.Before.BodyHash != c.After.BodyHash));
    }

    internal static async Task<bool> VerifyAsync(IReadOnlyList<NginxRouteCheck> checks, bool original,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Valid(checks)) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            foreach (var check in checks)
                if (!await VerifyOneAsync(check, original ? check.Before : check.After, deadline.Token)) return false;
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (Exception error) when (error is IOException or HttpRequestException or SocketException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static async Task<bool> VerifyOneAsync(NginxRouteCheck check, NginxRouteMarker marker, CancellationToken ct)
    {
        if (!NginxListener.IsLocal(check.Address)) return false;
        var address = IPAddress.Parse(check.Address);
        var tls = marker.CertificateHash != null;
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            MaxResponseHeadersLength = 16, MaxResponseDrainSize = 0,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    if (!IPAddress.IsLoopback(address))
                    {
                        socket.Bind(new IPEndPoint(address, 0));
                        if (!NginxListener.IsLocal(check.Address)) throw new IOException();
                    }
                    await socket.ConnectAsync(new IPEndPoint(address, check.Port), token);
                    if (socket.LocalEndPoint is not IPEndPoint source || !source.Address.Equals(address)
                        || !NginxListener.IsLocal(check.Address)) throw new IOException();
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        if (tls)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                // The same SNI may serve different leaves on the two authorized ports.
                // A resumed TLS session can reuse a prior leaf without a new certificate.
                AllowTlsResume = false,
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck
                },
                // Pinned private certificates may have no public CA. Still require hostname,
                // validity period and the exact reviewed leaf fingerprint.
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    certificate is X509Certificate2 leaf
                    && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0
                    && leaf.NotBefore.ToUniversalTime() <= DateTime.UtcNow && leaf.NotAfter.ToUniversalTime() >= DateTime.UtcNow
                    && Convert.ToHexStringLower(leaf.GetCertHash(HashAlgorithmName.SHA256)) == marker.CertificateHash
            };
        }
        using var client = new HttpClient(handler);
        var target = new UriBuilder(tls ? "https" : "http", check.Host, check.Port, check.Path).Uri;
        using var response = await client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)response.StatusCode != marker.Status || response.Content.Headers.ContentLength is > Limit
            || response.Content.Headers.ContentEncoding.Count != 0) return false;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[Limit + 1];
        var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: ct);
        return count is > 0 and <= Limit
            && Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, count))) == marker.BodyHash;
    }
}
