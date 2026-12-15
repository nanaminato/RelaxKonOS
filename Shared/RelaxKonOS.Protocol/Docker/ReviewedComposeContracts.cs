using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Docker;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComposeDeployIntent(
    [property: JsonRequired] ComposeSourceTarget Target,
    [property: JsonRequired] string SourceRef,
    [property: JsonRequired] string ReviewId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplyReviewedCompose(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] ComposeDeployIntent Intent)
{
    private const string Prefix = "docker:compose:";
    public string ElevationTarget() => Prefix + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(OperationId.ToString("N") + "\n" + Intent.ReviewId)));

    public static bool ValidElevationTarget(string value) =>
        value.Length == Prefix.Length + 64 && value.StartsWith(Prefix, StringComparison.Ordinal) &&
        value[Prefix.Length..].All(char.IsAsciiHexDigitUpper);
}

public enum ComposePhase { Prepared, Dispatching, Unconfirmed, Verified, NotDispatched, CompletionRecorded }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComposeReceipt(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ComposePhase>))] ComposePhase Phase,
    [property: JsonRequired] DateTimeOffset UpdatedAt) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (OperationId == Guid.Empty || !Enum.IsDefined(Phase) || UpdatedAt == default || UpdatedAt.Offset != TimeSpan.Zero)
            throw new JsonException("Invalid Compose operation receipt.");
    }
}
