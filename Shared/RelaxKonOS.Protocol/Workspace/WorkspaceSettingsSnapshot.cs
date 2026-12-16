using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Workspace;

/// <summary>One registry root. Revision zero represents an unmaterialized default.</summary>
public sealed record WorkspaceSettingsSnapshot<T>(
    [property: JsonRequired] T Value,
    [property: JsonRequired] long Revision,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? PersistedRevision) where T : class;

/// <summary>Replace the root only if it is still at the revision the caller read.</summary>
public sealed record WorkspaceSettingsUpdate<T>(T Value, long? ExpectedRevision) where T : class;
