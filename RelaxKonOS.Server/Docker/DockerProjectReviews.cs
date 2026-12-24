using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>Review credentials are scoped to this process and login. Only the
/// operation receipt, never a credential, may outlive either of them.</summary>
internal sealed class DockerProjectReviews(Func<ClaimsPrincipal, bool> active, TimeProvider? clock = null)
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private long Now => (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();

    internal void RequireLive(ClaimsPrincipal principal)
    {
        if (!active(principal)) throw new UnauthorizedAccessException();
    }

    internal DockerStackActionReview Issue(ClaimsPrincipal principal, string name, string action, DockerProjectImpact impact)
    {
        RequireLive(principal);
        if (!DockerStackValidation.IsValidReference(impact.Revision) || impact.Containers < 0 ||
            impact.Networks < 0 || impact.Volumes < 0) throw new DockerStackException(DockerStackProblem.DefinitionChanged);
        var until = (Now + 300).ToString(CultureInfo.InvariantCulture);
        return new(name, action, impact.Revision, impact.Containers, impact.Networks, impact.Volumes,
            until + "." + Convert.ToHexString(Sign(principal, name, action, impact.Revision, until)));
    }

    internal void Verify(ClaimsPrincipal principal, string name, string action, DockerStackActionRequest request)
    {
        RequireLive(principal);
        var now = Now;
        if (request.ReviewId is not { Length: 75 } token || token[10] != '.' ||
            !long.TryParse(token[..10], NumberStyles.None, CultureInfo.InvariantCulture, out var until) ||
            until <= now || until > now + 300 || !DockerStackValidation.IsValidReference(token[11..]) ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(token[11..]),
                Sign(principal, name, action, request.ExpectedRevision, token[..10])))
            throw new DockerStackException(DockerStackProblem.DefinitionChanged);
    }

    private byte[] Sign(ClaimsPrincipal principal, string name, string action, string revision, string until)
    {
        var claims = principal.Claims.OrderBy(c => c.Type, StringComparer.Ordinal)
            .ThenBy(c => c.Value, StringComparer.Ordinal).Select(c => new { c.Type, c.Value });
        return HMACSHA256.HashData(_key, JsonSerializer.SerializeToUtf8Bytes(new { claims, name, action, revision, until }));
    }
}
