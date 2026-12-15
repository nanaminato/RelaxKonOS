using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.FileServices;

public enum ShareChangeKind { Patch = 1, RemoveDefinition }

// Null means omitted. To clear a description the caller supplies an explicit empty string.
public sealed record SharePropertyPatch(string? Description = null, bool? ReadOnly = null);

[JsonConverter(typeof(ShareChangeIntentConverter))]
public sealed record ShareChangeIntent(ShareChangeKind Kind, string ShareRef, string? ExpectedRevision,
    SharePropertyPatch? Patch = null)
{
    public bool ValidShape() => !string.IsNullOrWhiteSpace(ShareRef) && ShareRef.Length <= 256 &&
        ExpectedRevision is not { Length: > 128 } && Kind switch
        {
            ShareChangeKind.RemoveDefinition => Patch == null,
            ShareChangeKind.Patch => Patch != null && (Patch.Description != null || Patch.ReadOnly != null)
                && (Patch.Description is not { } text ||
                    text.Length <= 255 && text == text.Trim() && !text.Any(char.IsControl)),
            _ => false
        };
}

public sealed record SharePropertyDifference(string Field, string? Before, string? After);

public sealed record ShareChangePreview(
    [property: JsonRequired] string ReviewId,
    [property: JsonRequired] DateTimeOffset ExpiresAtUtc,
    [property: JsonRequired] IReadOnlyList<SharePropertyDifference> Differences,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? ReloadRequired,
    [property: JsonRequired] bool AccessMayChange,
    [property: JsonRequired] bool DirectoryPreserved,
    [property: JsonRequired] IReadOnlyList<string> Blockers,
    [property: JsonRequired] ActionDecision Apply);

// Do not let the host's case-insensitive, last-property-wins JSON defaults reinterpret a patch.
internal sealed class ShareChangeIntentConverter : JsonConverter<ShareChangeIntent>
{
    public override ShareChangeIntent Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        Check(root, "kind", "shareRef", "expectedRevision", "patch");
        var kind = Text(root, "kind") switch
        {
            "patch" => ShareChangeKind.Patch,
            "removeDefinition" => ShareChangeKind.RemoveDefinition,
            _ => throw new JsonException()
        };
        SharePropertyPatch? patch = null;
        if (root.TryGetProperty("patch", out var fields))
        {
            Check(fields, "description", "readOnly");
            bool? readOnly = null;
            if (fields.TryGetProperty("readOnly", out var flag))
                readOnly = flag.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => throw new JsonException()
                };
            patch = new(Text(fields, "description"), readOnly);
        }
        var result = new ShareChangeIntent(kind, Text(root, "shareRef") ?? throw new JsonException(),
            Text(root, "expectedRevision"), patch);
        return result.ValidShape() ? result : throw new JsonException();
    }

    private static void Check(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new JsonException();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!seen.Add(property.Name) || !names.Contains(property.Name, StringComparer.Ordinal))
                throw new JsonException();
    }

    private static string? Text(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, ShareChangeIntent value, JsonSerializerOptions options)
    {
        if (!value.ValidShape()) throw new JsonException();
        writer.WriteStartObject();
        writer.WriteString("kind", value.Kind == ShareChangeKind.Patch ? "patch" : "removeDefinition");
        writer.WriteString("shareRef", value.ShareRef);
        if (value.ExpectedRevision != null) writer.WriteString("expectedRevision", value.ExpectedRevision);
        if (value.Patch is { } patch)
        {
            writer.WriteStartObject("patch");
            if (patch.Description != null) writer.WriteString("description", patch.Description);
            if (patch.ReadOnly is { } readOnly) writer.WriteBoolean("readOnly", readOnly);
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }
}
