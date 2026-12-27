using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.Server.WebServer;

internal enum SiteReload { Unknown, Failed, Confirmed }
internal enum SiteExchange { Unknown, Conflict, Applied }

// Only digests go into the ordinary journal. The executor holds the protected snapshot under
// the operation id, including ACLs, owner, attributes and the original file contents.
internal sealed record NativeSiteProof(string FileHash, string OriginalHash, string CandidateHash,
    string GraphHash, bool Running)
{
    private static string Hash(ReadOnlySpan<byte> input) => Convert.ToHexStringLower(SHA256.HashData(input));
    internal static NativeSiteProof From(NginxPlannedChange plan) =>
        new(Hash(Encoding.UTF8.GetBytes(plan.Patch.Origin.Identity)), Hash(plan.Patch.Origin.Syntax.Source.Span),
            Hash(plan.Patch.Candidate.Span), plan.GraphRevision, plan.Preview.RequiresReload);

    internal bool IsCandidate(ReadOnlySpan<byte> bytes) => CandidateHash == Hash(bytes);
    internal bool Matches(NginxFileImage image) => FileHash == Hash(Encoding.UTF8.GetBytes(image.Identity))
        && OriginalHash == Hash(image.Bytes);
}
