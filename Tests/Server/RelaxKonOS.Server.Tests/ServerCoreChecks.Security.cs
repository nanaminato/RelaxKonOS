internal static partial class ServerCoreChecks
{
internal static void VerifyFileElevationSessionScope(string root)
{
    var directory = Path.Combine(root, "protected");
    var nestedFile = Path.Combine(directory, "nested", "file.txt");
    var sibling = Path.Combine(root, "unrelated", "file.txt");
    var principal = Principal("jwt-one");
    var otherPrincipal = Principal("jwt-two");
    var store = new FileElevationSessionStore(new HostElevationSessionStore(new TestHostAccountPrivilegeService(), new UploadSessionChecks.SystemMode(), new HostElevationSessionState()));

    var expiry = store.Grant(principal, FileElevationCapability.Write, directory, includeDescendants: true);
    TestAssert.Assert(expiry > DateTimeOffset.UtcNow.AddMinutes(4), "File elevation grant did not retain the five-minute lifetime.");
    TestAssert.Assert(store.IsElevated(principal, FileElevationCapability.Write, directory, nestedFile), "A directory elevation grant did not cover a nested mutation target.");
    TestAssert.Assert(!store.IsElevated(principal, FileElevationCapability.Write, sibling), "A directory elevation grant leaked to a sibling path.");
    TestAssert.Assert(!store.IsElevated(otherPrincipal, FileElevationCapability.Write, nestedFile), "A directory elevation grant leaked to a different JWT.");

    var exactFile = Path.Combine(root, "exact", "file.txt");
    store.Grant(principal, FileElevationCapability.Write, exactFile);
    TestAssert.Assert(store.IsElevated(principal, FileElevationCapability.Write, exactFile), "An exact file elevation grant was not recognized.");
    TestAssert.Assert(!store.IsElevated(principal, FileElevationCapability.Write, Path.Combine(exactFile, "child")), "An exact file elevation grant unexpectedly covered descendants.");

    var request = new RelaxKonOS.Protocol.Files.FileElevationRequest(directory, "password", [Path.Combine(root, "second")], IncludeDescendants: true);
    var json = JsonSerializer.Serialize(request, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
    TestAssert.Assert(json.Contains("includeDescendants", StringComparison.Ordinal) && json.Contains("relatedPaths", StringComparison.Ordinal),
        "File elevation request lost its multi-directory grant contract.");
}

internal static void VerifyHostElevationCapabilityScope(string root)
{
    var directory = Path.Combine(root, "capability-protected");
    var nestedFile = Path.Combine(directory, "nested", "file.txt");
    var principal = Principal("capability-jwt");
    var otherPrincipal = Principal("capability-other-jwt");
    var store = new HostElevationSessionStore(new TestHostAccountPrivilegeService(), new UploadSessionChecks.SystemMode(), new HostElevationSessionState());

    store.Grant(principal, HostElevationCapability.FileCopy, directory, includeDescendants: true, "test");
    TestAssert.Assert(store.IsGranted(principal, HostElevationCapability.FileCopy, nestedFile), "Capability grant did not cover its descendant scope.");
    TestAssert.Assert(!store.IsGranted(principal, HostElevationCapability.FileDelete, nestedFile), "File copy grant leaked to file delete.");
    TestAssert.Assert(!store.IsGranted(otherPrincipal, HostElevationCapability.FileCopy, nestedFile), "Capability grant leaked to a different JWT.");
    store.Revoke(principal);
    TestAssert.Assert(!store.IsGranted(principal, HostElevationCapability.FileCopy, nestedFile), "Revoked JWT retained an elevation grant.");

    var nonFileDescendantRejected = false;
    try { store.Grant(principal, HostElevationCapability.NativeServiceAction, "relaxkonos-server.service", includeDescendants: true, "test"); }
    catch (ArgumentException) { nonFileDescendantRejected = true; }
    TestAssert.Assert(nonFileDescendantRejected, "A non-file capability must not receive a descendant scope.");

    var request = new FileElevationRequest(directory, "password", Capability: FileElevationCapability.Copy);
    var json = JsonSerializer.Serialize(request, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
    TestAssert.Assert(json.Contains("capability", StringComparison.Ordinal), "File elevation request did not serialize its operation capability.");
}

internal static async Task VerifyPrivilegedOperationProtocolAsync()
{
    var requestProperties = typeof(PrivilegedOperationRequest).GetProperties().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    TestAssert.Assert(!requestProperties.Contains("Executable") && !requestProperties.Contains("Arguments") && !requestProperties.Contains("StandardInputBase64"),
        "The privileged protocol must not expose a generic command-execution surface.");
    TestAssert.Assert(Enum.IsDefined(PrivilegedOperationKind.ProxyMihomoInstallSystemService)
        && Enum.IsDefined(PrivilegedOperationKind.NginxPackageInstall)
        && Enum.IsDefined(PrivilegedOperationKind.NginxConfigurationTest)
        && Enum.IsDefined(PrivilegedOperationKind.NginxRuntimeStatus), "Dedicated Nginx and Mihomo Helper operations are missing.");
    TestAssert.Assert(Enum.IsDefined(PrivilegedOperationKind.AuthenticateSystemUser)
        && Enum.GetValues<SystemAuthenticationResult>().SequenceEqual([
            SystemAuthenticationResult.Success, SystemAuthenticationResult.InvalidCredentials, SystemAuthenticationResult.AccountLocked,
            SystemAuthenticationResult.PasswordExpired, SystemAuthenticationResult.AccountUnavailable, SystemAuthenticationResult.PermissionDenied,
            SystemAuthenticationResult.PamError, SystemAuthenticationResult.InternalError]),
        "System authentication must use the fixed Helper operation and stable result classification.");

    var transport = new CapturingPrivilegedTransport();
    var nginx = new PrivilegedNginxOperations(transport);
    TestAssert.Assert((await nginx.ApplySystemServiceActionAsync(NginxSystemServiceAction.Reload)).Success, "Nginx fixed service operation was not accepted by the transport facade.");
    TestAssert.Assert(transport.LastRequest?.Operation == PrivilegedOperationKind.NginxSystemServiceAction
        && transport.LastRequest.NginxServiceAction == NginxSystemServiceAction.Reload,
        "Nginx facade did not preserve its closed lifecycle action.");
    TestAssert.Assert((await nginx.TestConfigurationAsync()).Success && transport.LastRequest?.Operation == PrivilegedOperationKind.NginxConfigurationTest,
        "Nginx facade did not preserve its closed configuration-test request.");
    TestAssert.Assert((await nginx.GetRuntimeStatusAsync()).Success && transport.LastRequest?.Operation == PrivilegedOperationKind.NginxRuntimeStatus,
        "Nginx facade did not preserve its closed runtime-status request.");
    TestAssert.Assert((await nginx.WriteManagedFileAsync("/etc/nginx/conf.d/relaxkonos.d/example.conf", Encoding.UTF8.GetBytes("server {}\n"))).Success,
        "Nginx managed-file write was not accepted by the transport facade.");
    TestAssert.Assert(transport.LastRequest?.Operation == PrivilegedOperationKind.NginxWriteManagedFile
        && transport.LastRequest.Path == "/etc/nginx/conf.d/relaxkonos.d/example.conf"
        && !string.IsNullOrWhiteSpace(transport.LastRequest.ContentBase64),
        "Nginx facade did not preserve its closed managed-file write request.");
    TestAssert.Assert((await nginx.MoveManagedFileAsync("/etc/nginx/conf.d/relaxkonos.stage.conf", "/etc/nginx/conf.d/relaxkonos.conf", overwrite: false)).Success,
        "Nginx managed-file move was not accepted by the transport facade.");
    TestAssert.Assert(transport.LastRequest?.Operation == PrivilegedOperationKind.NginxMoveManagedFile
        && transport.LastRequest.Path == "/etc/nginx/conf.d/relaxkonos.stage.conf"
        && transport.LastRequest.DestinationPath == "/etc/nginx/conf.d/relaxkonos.conf"
        && transport.LastRequest.Overwrite == false,
        "Nginx facade did not preserve its closed managed-file move request.");
    TestAssert.Assert((await nginx.DeleteManagedFileAsync("/etc/nginx/conf.d/relaxkonos.conf")).Success,
        "Nginx managed-file deletion was not accepted by the transport facade.");
    TestAssert.Assert(transport.LastRequest?.Operation == PrivilegedOperationKind.NginxDeleteManagedFile
        && transport.LastRequest.Path == "/etc/nginx/conf.d/relaxkonos.conf",
        "Nginx facade did not preserve its closed managed-file deletion request.");
    TestAssert.Assert((await nginx.GrantStaticSiteReadAccessAsync("/srv/relaxkon/frontend/browser")).Success,
        "Nginx static-site access grant was not accepted by the transport facade.");
    TestAssert.Assert(transport.LastRequest?.Operation == PrivilegedOperationKind.NginxGrantStaticSiteReadAccess
        && transport.LastRequest.Path == "/srv/relaxkon/frontend/browser",
        "Nginx facade did not preserve its closed static-site access grant request.");

    var services = new PrivilegedNativeServiceOperations(transport);
    TestAssert.Assert((await services.ApplyAsync("relaxkonos-server.service", PrivilegedServiceAction.Restart)).Success, "Native service operation was not accepted by the transport facade.");
    TestAssert.Assert(transport.LastRequest?.Operation == PrivilegedOperationKind.NativeServiceAction
        && transport.LastRequest.ServiceId == "relaxkonos-server.service" && transport.LastRequest.ServiceAction == PrivilegedServiceAction.Restart,
        "Native-service facade did not preserve its allowlisted structured request.");

    await using var firewallExecution = new CollectibleFirewallExecution(new(HostPlatformKind.Linux,
            new FirewallHostOperations(transport), new FirewallExecutionLog(NullLogger.Instance)));
        var firewall = firewallExecution.Module.Firewall;
    TestAssert.Assert((await firewall.SetEnabledAsync(true, CancellationToken.None)).Success,
        "Firewall operation was not accepted by the transport facade.");
    TestAssert.Assert(transport.LastRequest?.Operation == PrivilegedOperationKind.FirewallUfwSetEnabled
        && transport.LastRequest.FirewallEnabled == true,
        "Firewall facade did not preserve its closed enabled-state request.");
}

internal static void VerifyLinuxSystemAuthenticationProvider()
{
    if (!OperatingSystem.IsLinux()) return;
    TestAssert.Assert(LinuxPamProvider.IsValidPamServiceName("login") && LinuxPamProvider.IsValidPamServiceName("relaxkonos-user_1.0"),
        "Valid PAM service names were rejected.");
    TestAssert.Assert(!LinuxPamProvider.IsValidPamServiceName("../login") && !LinuxPamProvider.IsValidPamServiceName("login/service")
        && !LinuxPamProvider.IsValidPamServiceName(""), "Unsafe PAM service names were accepted.");
    var username = Environment.UserName;
    var accepted = new SystemAuthenticationTransport(new(true, SystemAuthenticationResult: SystemAuthenticationResult.Success));
    var provider = new LinuxPamProvider(accepted);
    var verified = provider.Verify(username, "server-test-password-not-a-secret");
    TestAssert.Assert(verified.Success && accepted.LastRequest is { Operation: PrivilegedOperationKind.AuthenticateSystemUser,
            SystemAuthenticationUsername: var sentUser, SystemAuthenticationPassword: "server-test-password-not-a-secret" }
        && sentUser == username, "Linux Provider did not use the fixed Helper system-authentication request.");

    foreach (var (status, error) in new[]
    {
        (SystemAuthenticationResult.InvalidCredentials, CredentialError.BadCredentials),
        (SystemAuthenticationResult.AccountLocked, CredentialError.AccountLockedOut),
        (SystemAuthenticationResult.PasswordExpired, CredentialError.PasswordExpired),
        (SystemAuthenticationResult.AccountUnavailable, CredentialError.AccountExpired),
        (SystemAuthenticationResult.PermissionDenied, CredentialError.AccountRestriction),
        (SystemAuthenticationResult.PamError, CredentialError.Unknown),
        (SystemAuthenticationResult.InternalError, CredentialError.Unknown),
    })
    {
        var result = new LinuxPamProvider(new SystemAuthenticationTransport(new(false, SystemAuthenticationResult: status)))
            .Verify(username, "server-test-password-not-a-secret");
        TestAssert.Assert(!result.Success && result.Error == error, $"Linux Provider did not map {status} safely.");
    }

    var unavailable = new LinuxPamProvider().Verify(username, "server-test-password-not-a-secret");
    TestAssert.Assert(!unavailable.Success && unavailable.Error == CredentialError.Unknown,
        "Linux Provider must not fall back to in-process PAM when its Helper transport is unavailable.");
    var password = "server-test-password-not-a-secret";
    var log = new CapturingLogger<LocalPrivilegedOperationRunner>();
    var unavailableTransport = new LocalPrivilegedOperationRunner(new PrivilegedHelperOptions(), log);
    var unavailableResult = unavailableTransport.ExecuteAsync(new(PrivilegedOperationKind.AuthenticateSystemUser,
        SystemAuthenticationUsername: username, SystemAuthenticationPassword: password)).GetAwaiter().GetResult();
    TestAssert.Assert(unavailableResult.ProblemCode == PrivilegedProblemCode.HelperUnavailable && log.Entries.All(entry => !entry.Contains(password, StringComparison.Ordinal)),
        "Privileged Helper transport logging exposed a system-authentication password.");
    var responseJson = JsonSerializer.Serialize(new PrivilegedOperationResult(false, SystemAuthenticationResult: SystemAuthenticationResult.InvalidCredentials));
    TestAssert.Assert(!responseJson.Contains("server-test-password-not-a-secret", StringComparison.Ordinal),
        "System authentication result serialization exposed a password.");
}

internal static void VerifySmbProtocolAndElevationContract()
{
    TestAssert.Assert(Enum.GetValues<FileServiceProtocol>().SequenceEqual([FileServiceProtocol.Smb]), "File Services V1 must expose SMB only.");
    TestAssert.Assert(Enum.IsDefined(PrivilegedOperationKind.SmbDetect) && Enum.IsDefined(PrivilegedOperationKind.SmbChangeLinuxShare)
        && Enum.IsDefined(PrivilegedOperationKind.SmbCreateWindowsShare)
        && Enumerable.Range(1, 3).All(i => !Enum.IsDefined(PrivilegedOperationKind.SmbChangeLinuxShare + i))
        && Enum.IsDefined(PrivilegedOperationKind.SmbReadUsers)
        && Enum.IsDefined(PrivilegedOperationKind.SmbSetUserPassword), "Closed SMB Helper operations are missing.");
    TestAssert.Assert(FileServiceApiRoutes.Status.EndsWith("/file-services/smb/status", StringComparison.Ordinal)
        && FileServiceApiRoutes.SharePermissionApply.EndsWith("/{shareRef}/permissions/apply", StringComparison.Ordinal)
        && FileServiceApiRoutes.UserPassword.EndsWith("/password", StringComparison.Ordinal), "SMB API routes changed unexpectedly.");
    var properties = typeof(FileShareDto).GetProperties().Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    TestAssert.Assert(!properties.Contains("password"), "A share response must never contain a password.");
    var secretRequest = JsonSerializer.Serialize(new SetSambaPasswordRequest("not-a-real-password"), RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
    TestAssert.Assert(secretRequest.Contains("password", StringComparison.Ordinal) && !typeof(FileServiceOperationResultDto).GetProperties().Any(x => x.Name.Contains("password", StringComparison.OrdinalIgnoreCase)),
        "Samba passwords must be write-only protocol input.");
    var securitySnapshotProperties = typeof(SmbWindowsServerSecuritySnapshot).GetProperties().Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    TestAssert.Assert(securitySnapshotProperties.SetEquals(["SnapshotHash", "Smb1Enabled", "Smb2Enabled", "AuthenticatedUserSharingEnabled", "NullSessionsDisabled", "Compliant"]),
        "Windows security snapshots must expose only the non-secret baseline state and hash.");
    var store = new HostElevationSessionStore(new TestHostAccountPrivilegeService(), new UploadSessionChecks.SystemMode(), new HostElevationSessionState()); var first = Principal("smb-jti-one"); var second = Principal("smb-jti-two");
    store.Grant(first, HostElevationCapability.SmbManage, "smb:managed", false, "test");
    TestAssert.Assert(store.IsGranted(first, HostElevationCapability.SmbManage, "smb:managed"), "Exact SMB elevation grant was not honored.");
    TestAssert.Assert(!store.IsGranted(first, HostElevationCapability.SmbManage, "smb:other") && !store.IsGranted(second, HostElevationCapability.SmbManage, "smb:managed"),
        "SMB elevation grant leaked across target or JWT jti.");
}

internal static void VerifyAppPermissionEvaluator()
{
    var appId = new AppId("com.relaxkonos.tests.permissions");
    var manifest = new ApplicationManifest(appId, "Permission tests", RequestedPermissions: [AppPermissions.ServerFilesRead]);
    var store = new MemoryPermissionStore();
    var evaluator = new AppPermissionEvaluator(new TestPolicyProvider(), store);
    var development = new AppIdentity(appId, AppTrustLevel.Development, "test package");
    var builtIn = new AppIdentity(appId, AppTrustLevel.BuiltIn, "test host");

    TestAssert.Assert(evaluator.Evaluate(development, manifest, "unknown.capability") == PermissionDecision.Deny,
        "Unknown capability was not denied.");
    TestAssert.Assert(evaluator.Evaluate(development, manifest, AppPermissions.ServerFilesWrite) == PermissionDecision.Deny,
        "A capability absent from the manifest was not denied.");
    TestAssert.Assert(evaluator.Evaluate(development, manifest, AppPermissions.ServerFilesRead) == PermissionDecision.Prompt,
        "A declared third-party capability should prompt by default.");
    TestAssert.Assert(evaluator.Evaluate(builtIn, manifest, AppPermissions.ServerFilesRead) == PermissionDecision.Allow,
        "A declared built-in policy capability was not allowed.");

    store.Replace(appId, AppPermissions.ServerFilesRead,
        [new PermissionGrant(appId, AppPermissions.ServerFilesRead, PermissionScope.None, GrantSource.ExplicitDeny)]);
    TestAssert.Assert(evaluator.Evaluate(builtIn, manifest, AppPermissions.ServerFilesRead) == PermissionDecision.Deny,
        "Explicit deny did not override the built-in default.");
    store.Replace(appId, AppPermissions.ServerFilesRead,
        [new PermissionGrant(appId, AppPermissions.ServerFilesRead, PermissionScope.None, GrantSource.Temporary, DateTimeOffset.UtcNow.AddSeconds(-1))]);
    TestAssert.Assert(evaluator.Evaluate(development, manifest, AppPermissions.ServerFilesRead) == PermissionDecision.Prompt,
        "Expired temporary grant was treated as active.");

    var instant = DateTimeOffset.UnixEpoch;
    var temporary = new PermissionGrant(appId, AppPermissions.ServerFilesRead, PermissionScope.None, GrantSource.Temporary);
    TestAssert.Assert(!temporary.IsActive(instant) && !(temporary with { ExpiresAt = instant }).IsActive(instant)
        && (temporary with { ExpiresAt = instant.AddTicks(1) }).IsActive(instant),
        "Temporary approvals require an explicit, strictly future expiration.");
    store.Replace(appId, AppPermissions.ServerFilesRead,
        [temporary, temporary with { Source = GrantSource.User, AppId = new("other.app") },
            temporary with { Source = GrantSource.User, Capability = AppPermissions.ServerFilesWrite }]);
    TestAssert.Assert(evaluator.Evaluate(development, manifest, AppPermissions.ServerFilesRead) == PermissionDecision.Prompt,
        "A grant from another subject or capability must not authorize this request.");

    var scope = PermissionScope.Path(Path.Combine(Path.GetTempPath(), "relaxkonos-permission-root"));
    TestAssert.Assert(scope.Matches(PermissionScope.Path(Path.Combine(Path.GetTempPath(), "relaxkonos-permission-root", "nested", "file.txt"))),
        "Path scope did not match a descendant.");
    TestAssert.Assert(!scope.Matches(PermissionScope.Path(Path.Combine(Path.GetTempPath(), "relaxkonos-permission-root-other", "file.txt"))),
        "Path scope leaked through a string prefix.");
}
}
