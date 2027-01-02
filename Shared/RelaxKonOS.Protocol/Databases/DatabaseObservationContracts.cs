using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Databases;

public enum DatabaseEngineKind { PostgreSql = 1, MySql = 2 }
public enum DatabaseInstanceSource { NativeService = 1, Container = 2, ExplicitRemote = 3 }
public enum DatabaseServiceState { Unknown = 0, Running, Stopped, Unavailable, Unsupported }
public enum DatabaseConnectionState { NotTested = 0, Verified, AuthRequired, Failed, Unavailable }
public enum DatabaseCredentialState { Missing = 0, Available, KeyUnavailable, Revoked }
public enum DatabaseMaintenanceEvidence { None = 0, Verified, Drifted, Unavailable }
public enum DatabaseBackupState { None = 0, Scheduled, Pending, Verified, AttentionRequired }

public sealed record DatabaseInstanceItem(
    [property: JsonRequired] string InstanceRef,
    [property: JsonRequired] DatabaseEngineKind Engine,
    [property: JsonRequired] DatabaseInstanceSource Source,
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Version,
    [property: JsonRequired] DatabaseServiceState ServiceState,
    [property: JsonRequired] DatabaseConnectionState ConnectionState,
    [property: JsonRequired] DatabaseCredentialState CredentialState,
    [property: JsonRequired] DatabaseMaintenanceEvidence MaintenanceEvidence,
    [property: JsonRequired] DatabaseBackupState BackupState,
    [property: JsonRequired] string Revision,
    [property: JsonRequired] ActionDecision TestConnection,
    [property: JsonRequired] ActionDecision ObserveObjects,
    [property: JsonRequired] ActionDecision Maintenance,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? CredentialRef) : IJsonOnDeserialized
{
    public static bool ValidReference(string? value) =>
        value is { Length: 128 } && value.All(char.IsAsciiHexDigitUpper);

    public static bool ValidDigest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    public void OnDeserialized()
    {
        if (!ValidReference(InstanceRef) || !ValidDigest(Revision) ||
            !Enum.IsDefined(Engine) || !Enum.IsDefined(Source) ||
            !Enum.IsDefined(ServiceState) || !Enum.IsDefined(ConnectionState) ||
            !Enum.IsDefined(CredentialState) || !Enum.IsDefined(MaintenanceEvidence) ||
            !Enum.IsDefined(BackupState) ||
            string.IsNullOrWhiteSpace(DisplayName) || DisplayName.Length > 128 || DisplayName.Any(char.IsControl) ||
            CredentialRef == Guid.Empty || CredentialRef.HasValue && CredentialState != DatabaseCredentialState.Available ||
            CredentialRef.HasValue != (TestConnection?.Availability is ActionAvailability.Allowed or ActionAvailability.RequiresConfirmation) ||
            Source == DatabaseInstanceSource.Container &&
                (CredentialState != DatabaseCredentialState.Missing || ConnectionState != DatabaseConnectionState.NotTested ||
                 MaintenanceEvidence != DatabaseMaintenanceEvidence.None || BackupState != DatabaseBackupState.None ||
                 TestConnection?.Availability != ActionAvailability.Denied || ObserveObjects?.Availability != ActionAvailability.Denied ||
                 Maintenance?.Availability != ActionAvailability.Denied) ||
            TestConnection?.Action != "database.testConnection" ||
            ObserveObjects?.Action != "database.observeObjects" ||
            Maintenance?.Action != "database.maintenance" ||
            (Source != DatabaseInstanceSource.NativeService || MaintenanceEvidence != DatabaseMaintenanceEvidence.Verified) &&
            Maintenance.Availability is ActionAvailability.Allowed or ActionAvailability.RequiresConfirmation)
            throw new JsonException();
        TestConnection.OnDeserialized();
        ObserveObjects.OnDeserialized();
        Maintenance.OnDeserialized();
    }
}

public sealed record DatabaseConnectionTestResult(
    [property: JsonRequired] string InstanceRef,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ConnectionRef,
    [property: JsonRequired] DatabaseConnectionState State,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ServerVersion,
    [property: JsonRequired] bool IdentityVerified) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (!DatabaseInstanceItem.ValidReference(InstanceRef) || !Enum.IsDefined(State) ||
            ConnectionRef != null && !DatabaseInstanceItem.ValidReference(ConnectionRef) ||
            State == DatabaseConnectionState.Verified && (ConnectionRef == null || !IdentityVerified))
            throw new JsonException();
    }
}

public sealed record DatabaseObjectItem(
    [property: JsonRequired] string ObjectRef,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string Name,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Owner) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (!DatabaseInstanceItem.ValidDigest(ObjectRef) ||
            Kind is not ("database" or "schema" or "table") ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 128 || Name.Any(char.IsControl))
            throw new JsonException();
    }
}

public sealed record DatabaseObjectObservation(
    [property: JsonRequired] string InstanceRef,
    [property: JsonRequired] string ConnectionRef,
    [property: JsonRequired] Observation<DatabaseObjectItem> Objects);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TestDatabaseConnectionRequest(
    [property: JsonRequired] string InstanceRef,
    [property: JsonRequired] Guid CredentialRef);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ObserveDatabaseObjectsRequest(
    [property: JsonRequired] string InstanceRef,
    [property: JsonRequired] string ConnectionRef,
    [property: JsonRequired] Guid CredentialRef,
    string? ParentRef = null);

public static class DatabaseObservationRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string Instances = $"/{V1}/databases/{{engine}}/instances";
    public const string TestConnection = $"/{V1}/databases/{{engine}}/connections/test";
    public const string Objects = $"/{V1}/databases/{{engine}}/objects";

    public static string EngineSegment(DatabaseEngineKind engine) => engine switch
    {
        DatabaseEngineKind.PostgreSql => "postgresql",
        DatabaseEngineKind.MySql => "mysql",
        _ => throw new ArgumentOutOfRangeException(nameof(engine))
    };
}
