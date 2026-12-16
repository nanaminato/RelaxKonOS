namespace RelaxKonOS.Protocol.FileServices;

public static class FileServiceApiRoutes
{
    public const string Smb = $"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/file-services/smb";
    public const string Status = Smb + "/status";
    public const string Capabilities = Smb + "/capabilities";
    public const string Start = Smb + "/start";
    public const string Stop = Smb + "/stop";
    public const string Restart = Smb + "/restart";
    public const string Shares = Smb + "/shares";
    public const string PendingShareOperations = Smb + "/operations/pending";
    public static string PendingOperations(Guid? after) => after is { } cursor
        ? PendingShareOperations + "?after=" + cursor.ToString("D") : PendingShareOperations;
    public const string ShareOperation = Smb + "/operations/{operationId:guid}";
    public static string Operation(Guid operationId) => ShareOperation.Replace("{operationId:guid}", operationId.ToString("D"), StringComparison.Ordinal);
    public const string ShareCreationContext = Shares + "/creation-context";
    public const string ShareApply = Shares + "/apply";
    public const string SharePreview = Shares + "/preview";
    public const string SharePermissionApply = SharePermissions + "/apply";
    public const string SharePermissionPreview = SharePermissions + "/preview";
    public const string SharePermissions = Shares + "/{shareRef}/permissions";
    public const string Users = Smb + "/users";
    public const string EnableUser = Users + "/{username}/enable";
    public const string DisableUser = Users + "/{username}/disable";
    public const string UserPassword = Users + "/{username}/password";
    public const string Connection = Smb + "/connection";

    /// <summary>Returns a route relative to the SMB endpoint group without duplicating literals in callers.</summary>
    public static string RelativeToSmb(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        if (!route.StartsWith(Smb, StringComparison.Ordinal))
            throw new ArgumentException("The route does not belong to the SMB API.", nameof(route));
        return route[Smb.Length..].TrimStart('/');
    }
}
