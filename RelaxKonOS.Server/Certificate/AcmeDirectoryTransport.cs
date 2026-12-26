using System.Security.Cryptography.X509Certificates;

namespace RelaxKonOS.Server.Certificate;

/// <summary>Trust a private directory CA only for requests to that directory's HTTPS origin.</summary>
internal sealed class AcmeDirectoryTransport : DelegatingHandler
{
    private readonly Uri? _origin;
    private readonly X509Certificate2? _root;

    public AcmeDirectoryTransport(CertificateOptions options)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        InnerHandler = handler;
        if (options.DirectoryRootDer is not { } encoded) return;

        if (!Uri.TryCreate(options.DirectoryUrl, UriKind.Absolute, out _origin) ||
            _origin.Scheme != Uri.UriSchemeHttps || _origin.UserInfo.Length != 0)
            throw new InvalidDataException("Invalid private ACME directory.");
        _root = LoadRoot(encoded);
        handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { _root },
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck
        };
    }

    internal static X509Certificate2 LoadRoot(string encoded)
    {
        if (encoded.Length is 0 or > 32768)
            throw new InvalidDataException("Invalid ACME trust anchor encoding.");
        var bytes = Convert.FromBase64String(encoded);
        var root = X509CertificateLoader.LoadCertificate(bytes);
        if (root.RawDataMemory.Span.SequenceEqual(bytes) &&
            root.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault()?.CertificateAuthority == true)
            return root;
        root.Dispose();
        throw new InvalidDataException("Expected one public DER CA certificate.");
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (_origin != null && (request.RequestUri is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } target ||
            target.Port != _origin.Port || !string.Equals(target.IdnHost, _origin.IdnHost, StringComparison.OrdinalIgnoreCase)))
            throw new HttpRequestException("Request outside the private ACME directory origin.");
        return base.SendAsync(request, ct);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _root?.Dispose();
    }
}
