using System.Net;

namespace RelaxKonOS.Client.Services.Auth;

internal static class UninstallResponse
{
    public static void Require(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        if (response.StatusCode != expected || response.Headers.CacheControl?.NoStore != true ||
            !response.Headers.TryGetValues("Referrer-Policy", out var policy) || !policy.SequenceEqual(["no-referrer"]))
            throw new InvalidDataException();
    }
}
