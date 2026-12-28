using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Databases;

[JsonConverter(typeof(JsonStringEnumConverter<MySqlAction>))]
public enum MySqlAction { Install, Initialize, Start, Stop, Verify, CreateDatabase, CreateAccount, SetGrant, ChangePassword, RecoverAdministrator, ConfigureRemote, Maintain }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MySqlRequest(bool Confirmed, MySqlAction? Action = null, long Revision = 0, Guid? RecoverOperationId = null, MySqlAccountCommand? Account = null, Guid? InstanceId = null, MySqlRemoteChange? Remote = null, MySqlMaintenanceCommand? Maintenance = null, string? InstallVersion = null)
{
    [JsonIgnore]
    public bool Valid
    {
        get
        {
            if (!Confirmed || InstallVersion is not null &&
                (Action != MySqlAction.Install || InstallVersion is not ("8.4.11" or "8.4.13"))) return false;
            if (RecoverOperationId is { } id)
                return id != Guid.Empty && Action is null && Revision == 0 && InstanceId is null &&
                    Account is null && Remote is null && Maintenance is null;
            if (Action is not { } action || Revision <= 0) return false;
            return action switch
            {
                MySqlAction.Install or MySqlAction.Initialize =>
                    InstanceId is null && Account is null && Remote is null && Maintenance is null,
                MySqlAction.Start or MySqlAction.Stop or MySqlAction.Verify or MySqlAction.RecoverAdministrator =>
                    InstanceId is { } target && target != Guid.Empty && Account is null && Remote is null && Maintenance is null,
                MySqlAction.Maintain =>
                    InstanceId is null && Account is null && Remote is null && Maintenance?.Valid == true,
                MySqlAction.ConfigureRemote =>
                    InstanceId is null && Account is null && Maintenance is null && Remote?.Valid == true,
                MySqlAction.CreateDatabase or MySqlAction.CreateAccount or MySqlAction.SetGrant or MySqlAction.ChangePassword =>
                    InstanceId is null && Remote is null && Maintenance is null && Account?.Valid(action) == true,
                _ => false
            };
        }
    }
}

public sealed record MySqlState(bool Supported, long Revision, bool Installed, Guid? InstanceId,
    bool Running, bool Verified, Guid? PendingOperationId, Guid? CommittedOperationId, string? ProblemCode, IReadOnlyList<string>? Databases = null, IReadOnlyList<MySqlAccount>? Accounts = null,
    MySqlAccountCommand? PendingAccount = null, bool PendingAdministratorRecovery = false, MySqlRemotePolicy? RemoteAccess = null, MySqlRemoteChange? PendingRemote = null,
    string? Version = null, MySqlMaintenanceCommand? PendingMaintenance = null, IReadOnlyList<MySqlBackup>? Backups = null,
    MySqlMaintenanceCommand? CommittedMaintenance = null, bool MaintenanceCompensated = false);

public static class MySqlRoutes
{
    public const string Credentials = "/" + RelaxKonOsEndpoints.ApiVersionPrefix + "/databases/mysql/credentials";
    public const string State = "/" + RelaxKonOsEndpoints.ApiVersionPrefix + "/databases/mysql";
}

[JsonConverter(typeof(JsonStringEnumConverter<MySqlGrant>))]
public enum MySqlGrant { ReadOnly, ReadWrite }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MySqlAccountCommand(Guid InstanceId, string Database, string? User = null, string? Host = null,
    MySqlGrant? Grant = null, Guid? CredentialReference = null)
{
    public bool Valid(MySqlAction action) => InstanceId != Guid.Empty && Name(Database) &&
        (action == MySqlAction.CreateDatabase
            ? User is null && Host is null && Grant is null && CredentialReference is null
            : Name(User) && Host == "localhost" && (action == MySqlAction.ChangePassword ? Grant is null :
                Grant is { } grant && Enum.IsDefined(grant)) &&
                (action == MySqlAction.SetGrant ? CredentialReference is null : CredentialReference is { } id && id != Guid.Empty));

    // Restrict database names so GRANT schema patterns cannot contain SQL wildcards.
    public static bool Name(string? value) => value is { Length: >= 1 and <= 32 } &&
        value[0] is >= 'a' and <= 'z' && value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9') &&
        value is not ("root" or "mysql" or "sys" or "information_schema" or "performance_schema");

    public static bool Password(string? value) => value is { Length: >= 16 and <= 128 } &&
        value.All(c => c is >= '!' and <= '~' && c is not ('\'' or '"' or '\\'));
}

public sealed record MySqlAccount(string Database, string User, string Host, MySqlGrant Grant,
    Guid CredentialReference, long CredentialRevision, Guid OwnershipId)
{
    public string Identity => User + "@" + Host;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MySqlSecrets(string Password, string? PreviousPassword = null)
{
    public override string ToString() => "MySqlSecrets [redacted]";
}
