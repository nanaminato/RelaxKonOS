using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.FileServices;

public enum ShareChangeKind { Patch = 1, RemoveDefinition, Create }

public sealed record ShareCreationIntent(string DirectoryRef, string Name, string Description,
    bool ReadOnly, bool Enabled, bool GuestAllowed, IReadOnlyList<FileSharePermissionDto> Permissions)
{
    public IReadOnlyList<SharePropertyDifference> Differences(string path)
    {
        var changes = new List<SharePropertyDifference>
        {
            new("name", null, this.Name),
            new("directory", null, path),
            new("description", null, this.Description),
            new("readOnly", null, this.ReadOnly ? "true" : "false"),
            new("enabled", null, this.Enabled ? "true" : "false"),
            new("guestAllowed", null, this.GuestAllowed ? "true" : "false")
        };
        foreach (var grant in this.Permissions)
            changes.Add(new("grant", null, grant.Principal + ":" + (grant.Access == FileShareAccess.Read ? "read" : "readWrite")));
        return changes;
    }

    internal bool ValidShape()
    {
        if (DirectoryRef is not { Length: > 40 and <= 40000 } || !DirectoryRef.StartsWith("sd_", StringComparison.Ordinal) ||
            Name is not { Length: > 0 and <= 80 } || Name.Trim() != Name || Name.Any(char.IsControl) ||
            Description is not { Length: <= 255 } || Description.Trim() != Description || Description.Any(char.IsControl) ||
            Permissions is not { Count: <= 128 } || Permissions.Count == 0 && !GuestAllowed) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Permissions.All(p => p?.Principal is { Length: > 0 and <= 256 } sid && sid.StartsWith("S-1-", StringComparison.Ordinal)
            && sid is not ("S-1-5-7" or "S-1-5-32-546") && seen.Add(sid) && Enum.IsDefined(p.Access)
            && (!ReadOnly || p.Access == FileShareAccess.Read) &&
            sid[4..].Split('-').All(part => part.Length > 0 && (part.Length == 1 || part[0] != '0') && part.All(char.IsAsciiDigit)));
    }
}

// Null means omitted. To clear a description the caller supplies an explicit empty string.
public sealed record SharePropertyPatch(string? Description = null, bool? ReadOnly = null);

[JsonConverter(typeof(ShareChangeIntentConverter))]
public sealed record ShareChangeIntent(ShareChangeKind Kind, string ShareRef, string? ExpectedRevision,
    SharePropertyPatch? Patch = null, ShareCreationIntent? Creation = null)
{
    public bool ValidShape() => !string.IsNullOrWhiteSpace(ShareRef) && ShareRef.Length <= 256 &&
        ExpectedRevision is not { Length: > 128 } && Kind switch
        {
            ShareChangeKind.Create => Patch == null && Creation?.ValidShape() == true &&
                ShareRef.StartsWith("sc_", StringComparison.Ordinal),
            ShareChangeKind.RemoveDefinition => Patch == null && Creation == null,
            ShareChangeKind.Patch => Creation == null && Patch != null && (Patch.Description != null || Patch.ReadOnly != null)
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
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        if (Text(root, "kind") == "create") return ReadCreation(root);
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

    private static ShareChangeIntent ReadCreation(JsonElement root)
    {
        Check(root, "kind", "parentRef", "expectedRevision", "creation");
        if (!root.TryGetProperty("creation", out var creation)) throw new JsonException();
        Check(creation, "directoryRef", "name", "description", "readOnly", "enabled", "guestAllowed", "permissions");
        if (!creation.TryGetProperty("permissions", out var permissions) ||
            permissions.ValueKind != JsonValueKind.Array || permissions.GetArrayLength() > 128) throw new JsonException();
        var grants = new List<FileSharePermissionDto>();
        foreach (var row in permissions.EnumerateArray())
        {
            Check(row, "principal", "access");
            grants.Add(new(Text(row, "principal") ?? throw new JsonException(), Text(row, "access") switch
            {
                "read" => FileShareAccess.Read,
                "readWrite" => FileShareAccess.ReadWrite,
                _ => throw new JsonException()
            }));
        }
        bool Flag(string key) => creation.TryGetProperty(key, out var value) &&
            value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw new JsonException();
        string Required(string key) => Text(creation, key) ?? throw new JsonException();
        var intent = new ShareChangeIntent(ShareChangeKind.Create, Text(root, "parentRef") ?? throw new JsonException(),
            Text(root, "expectedRevision"), Creation: new(Required("directoryRef"), Required("name"), Required("description"),
                Flag("readOnly"), Flag("enabled"), Flag("guestAllowed"), grants));
        return intent.ValidShape() ? intent : throw new JsonException();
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
        if (value.Creation is { } create)
        {
            writer.WriteString("kind", "create");
            writer.WriteString("parentRef", value.ShareRef);
            if (value.ExpectedRevision != null) writer.WriteString("expectedRevision", value.ExpectedRevision);
            writer.WriteStartObject("creation");
            writer.WriteString("directoryRef", create.DirectoryRef);
            writer.WriteString("name", create.Name);
            writer.WriteString("description", create.Description);
            writer.WriteBoolean("readOnly", create.ReadOnly);
            writer.WriteBoolean("enabled", create.Enabled);
            writer.WriteBoolean("guestAllowed", create.GuestAllowed);
            writer.WriteStartArray("permissions");
            foreach (var grant in create.Permissions)
            {
                writer.WriteStartObject();
                writer.WriteString("principal", grant.Principal);
                writer.WriteString("access", grant.Access == FileShareAccess.Read ? "read" : "readWrite");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
            return;
        }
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
