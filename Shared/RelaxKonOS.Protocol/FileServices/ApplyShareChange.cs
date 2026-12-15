using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.FileServices;

[JsonConverter(typeof(ApplyShareChangeConverter))]
public sealed record ApplyShareChange(Guid OperationId, string ReviewId, ShareChangeIntent Intent);

internal sealed class ApplyShareChangeConverter : JsonConverter<ApplyShareChange>
{
    public override ApplyShareChange Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
            !root.TryGetProperty("operationId", out var operation) || operation.ValueKind != JsonValueKind.String ||
            !operation.TryGetGuid(out var id) || id == Guid.Empty ||
            !root.TryGetProperty("reviewId", out var review) || review.ValueKind != JsonValueKind.String ||
            review.GetString() is not { Length: 46 } key || !key.StartsWith("sr_", StringComparison.Ordinal) ||
            !root.TryGetProperty("intent", out var intent) || intent.Deserialize<ShareChangeIntent>(options) is not { } change)
            throw new JsonException();
        return new(id, key, change);
    }

    public override void Write(Utf8JsonWriter writer, ApplyShareChange value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("operationId", value.OperationId);
        writer.WriteString("reviewId", value.ReviewId);
        writer.WritePropertyName("intent");
        JsonSerializer.Serialize(writer, value.Intent, options);
        writer.WriteEndObject();
    }
}
