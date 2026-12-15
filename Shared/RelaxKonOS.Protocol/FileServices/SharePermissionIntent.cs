using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Protocol.FileServices;

[JsonConverter(typeof(SharePermissionIntentConverter))]
public sealed record SharePermissionIntent(string? ExpectedRevision, string? PermissionRevision,
    IReadOnlyList<WindowsGrantChange> Changes);

public sealed record SharePermissionPreview(
    [property: JsonRequired] string ReviewId,
    [property: JsonRequired] DateTimeOffset ExpiresAtUtc,
    [property: JsonRequired] SharePermissionIntent Intent,
    [property: JsonRequired] ActionDecision Apply);

internal sealed class SharePermissionIntentConverter : JsonConverter<SharePermissionIntent>
{
    public override SharePermissionIntent Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        Check(root, "expectedRevision", "permissionRevision", "changes");
        if (!root.TryGetProperty("changes", out var array) || array.ValueKind != JsonValueKind.Array ||
            array.GetArrayLength() is 0 or > 128) throw new JsonException();
        var changes = new List<WindowsGrantChange>();
        foreach (var entry in array.EnumerateArray())
        {
            Check(entry, "sid", "before", "after");
            changes.Add(new(Text(entry, "sid") ?? throw new JsonException(), Access(entry, "before"), Access(entry, "after")));
        }
        if (!SmbWindowsPermissionsQuery.ValidChanges(changes)) throw new JsonException();
        return new(Text(root, "expectedRevision"), Text(root, "permissionRevision"), changes);
    }

    private static void Check(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new JsonException();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!seen.Add(property.Name) || !names.Contains(property.Name, StringComparer.Ordinal))
                throw new JsonException();
    }

    private static string? Text(JsonElement entry, string key) =>
        !entry.TryGetProperty(key, out var value) ? null :
        value.ValueKind == JsonValueKind.String ? value.GetString() : throw new JsonException();

    private static FileShareAccess? Access(JsonElement entry, string key)
    {
        if (!entry.TryGetProperty(key, out var field)) throw new JsonException();
        if (field.ValueKind == JsonValueKind.Null) return null;
        return Text(entry, key) switch
        {
            "read" => FileShareAccess.Read,
            "readWrite" => FileShareAccess.ReadWrite,
            _ => throw new JsonException()
        };
    }

    public override void Write(Utf8JsonWriter writer, SharePermissionIntent value, JsonSerializerOptions options)
    {
        if (!SmbWindowsPermissionsQuery.ValidChanges(value.Changes)) throw new JsonException();
        writer.WriteStartObject();
        if (value.ExpectedRevision != null) writer.WriteString("expectedRevision", value.ExpectedRevision);
        if (value.PermissionRevision != null) writer.WriteString("permissionRevision", value.PermissionRevision);
        writer.WriteStartArray("changes");
        foreach (var change in value.Changes)
        {
            writer.WriteStartObject();
            writer.WriteString("sid", change.Sid);
            WriteAccess("before", change.Before);
            WriteAccess("after", change.After);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();

        void WriteAccess(string key, FileShareAccess? access)
        {
            if (access == null) writer.WriteNull(key);
            else writer.WriteString(key, access == FileShareAccess.Read ? "read" : "readWrite");
        }
    }
}
