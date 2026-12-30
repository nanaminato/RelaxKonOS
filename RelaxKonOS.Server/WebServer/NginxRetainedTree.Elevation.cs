using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.WebServer;

// One short-lived channel per interactive elevation. Only the unelevated
// coordinator touches SQLite. The elevated worker never accepts a path.
[SupportedOSPlatform("windows")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PersonalNginxApproval(PersonalNginxInspection Check, string PlanId, DateTimeOffset ExpiresAt)
{
    internal const string Command = "--remove-personal-nginx-retention";
    internal const byte CheckGrant = 1, Begin = 2, CommitStage = 3, Finished = 4, Accepted = 5;
    internal static string PipeName(Guid nonce) => "RelaxKonOS.Nginx.Retention." + nonce.ToString("N");

    internal bool Valid(DateTimeOffset now) =>
        Check is { Target: { } target } && BrowserApiRoutes.IsRemovalPlanId(PlanId) &&
        target.Recovery?.OriginalPlanId != PlanId && ExpiresAt > now && ExpiresAt <= now.AddMinutes(5);

    internal static byte Read(PipeStream pipe, CancellationToken ct)
    {
        byte[] single = new byte[1];
        pipe.ReadExactlyAsync(single, ct).AsTask().GetAwaiter().GetResult();
        return single[0];
    }

    internal static void Send(PipeStream pipe, byte value, CancellationToken ct) =>
        pipe.WriteAsync(new byte[] { value }, ct).AsTask().GetAwaiter().GetResult();

    internal void WriteTo(PipeStream pipe, CancellationToken ct)
    {
        var document = JsonSerializer.SerializeToUtf8Bytes(this);
        if (document.Length > 4096) throw new InvalidDataException();
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, document.Length);
        pipe.WriteAsync(size, ct).AsTask().GetAwaiter().GetResult();
        pipe.WriteAsync(document, ct).AsTask().GetAwaiter().GetResult();
    }

    internal static PersonalNginxApproval ReadFrom(PipeStream pipe, CancellationToken ct)
    {
        var size = new byte[4];
        pipe.ReadExactlyAsync(size, ct).AsTask().GetAwaiter().GetResult();
        var length = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (length is not (> 0 and <= 4096)) throw new InvalidDataException();
        var document = new byte[length];
        pipe.ReadExactlyAsync(document, ct).AsTask().GetAwaiter().GetResult();
        var approval = JsonSerializer.Deserialize<PersonalNginxApproval>(document);
        if (approval == null || !approval.Valid(DateTimeOffset.UtcNow) ||
            !document.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(approval))) throw new InvalidDataException();
        return approval;
    }
}
