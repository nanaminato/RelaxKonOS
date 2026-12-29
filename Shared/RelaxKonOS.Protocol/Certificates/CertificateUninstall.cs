using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.Protocol.Certificates;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CertificateUninstallReview(string PlanId, Guid CertificateId, string PrimaryDomain,
    string FingerprintSha256, CertificateDeletionReviewDto Material, long ExpiresUnixSeconds, string Proof)
{
    public string ElevationTarget() => $"certificates/{CertificateId:D}/uninstall/{PlanId}/{Material.Revision}";

    public static bool ValidElevationTarget(string target) =>
        target.Split('/') is ["certificates", var raw, "uninstall", var plan, { Length: 64 } revision] &&
        Guid.TryParseExact(raw, "D", out var id) && id != Guid.Empty && raw == id.ToString("D") &&
        BrowserApiRoutes.IsRemovalPlanId(plan) && revision.All(char.IsAsciiHexDigitUpper);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CertificateUninstallRequest(CertificateUninstallReview Review, bool Confirmed);

public sealed record CertificateUninstallAuthorization(string PlanId, Guid CertificateId, string AuthorizationId, DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RevokeCertificateUninstallRequest(string AuthorizationId);

public sealed record CertificateUninstallReceipt(string PlanId, Guid CertificateId, int RemovedVersions);
