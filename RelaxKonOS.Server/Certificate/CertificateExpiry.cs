using RelaxKonOS.Protocol.Certificates;

namespace RelaxKonOS.Server.Certificate;

internal enum CertificateExpiry { Unknown, Clear, Warning, Expired }

internal static class CertificateExpiryPolicy
{
    internal static CertificateExpiry Observe(StoredCertificate certificate, DateTimeOffset at, DateTimeOffset threshold)
    {
        if (certificate.Id == Guid.Empty || certificate.Status is not (CertificateStatus.Active or CertificateStatus.Issued
            or CertificateStatus.Renewing or CertificateStatus.Expired or CertificateStatus.Revoked)
            || certificate.NotBefore >= certificate.NotAfter || certificate.NotBefore > at) return CertificateExpiry.Unknown;
        if (certificate.Status == CertificateStatus.Revoked || certificate.NotAfter > threshold) return CertificateExpiry.Clear;
        return certificate.NotAfter <= at ? CertificateExpiry.Expired : CertificateExpiry.Warning;
    }
}
