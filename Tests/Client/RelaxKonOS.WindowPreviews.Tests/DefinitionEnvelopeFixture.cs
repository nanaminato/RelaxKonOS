using System.Text.Json;
using RelaxKonOS.Protocol.Stateless;

internal static class DefinitionEnvelopeFixture
{
    internal static byte[] Guardian => Create("guardian.workload");
    internal static byte[] Subscription => Create("mihomo.subscription");

    internal static byte[] Create(string domain, long watermark = 0)
    {
        var id = Guid.Parse("12345678-1234-1234-1234-123456789abc");
        var manifest = new BusinessStateBundleManifest(id, domain, id.ToString("D"), id,
            DateTimeOffset.UnixEpoch, new string('A', 64), new string('B', 64), watermark, 1);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            Manifest = manifest, Nonce = new byte[12], Tag = new byte[16], Ciphertext = new byte[] { 1 }
        });
    }
}
