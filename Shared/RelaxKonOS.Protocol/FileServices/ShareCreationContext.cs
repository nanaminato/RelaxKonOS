using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.FileServices;

[JsonConverter(typeof(ShareCreationLocationConverter))]
public sealed record ShareCreationLocation(string Name, string Path);

public sealed record ShareCreationContext(
    [property: JsonRequired] string ParentRef,
    [property: JsonRequired] string ExpectedRevision,
    [property: JsonRequired] string DirectoryRef,
    [property: JsonRequired] DateTimeOffset ExpiresAtUtc);

internal sealed class ShareCreationLocationConverter : JsonConverter<ShareCreationLocation>
{
    public override ShareCreationLocation Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
            !root.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String)
            throw new JsonException();
        return new(name.GetString()!, path.GetString()!);
    }

    public override void Write(Utf8JsonWriter writer, ShareCreationLocation value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("name", value.Name);
        writer.WriteString("path", value.Path);
        writer.WriteEndObject();
    }
}
