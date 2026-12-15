using Microsoft.AspNetCore.Http;
using RelaxKonOS.Server.Files;

internal static partial class ServerCoreChecks
{
/// <summary>
/// Eligibility is one shared rule: login reports the same answer the first folder open would
/// otherwise be the first to reveal. Every refusal keeps its own reason and says what to do instead.
/// </summary>
internal static void VerifyUserExecutionEligibility()
{
    // Reason and code are one-to-one, so a client localizes from a name it can trust.
    var root = new PlatformUserInfo("0", "root", HostPlatformKind.Linux, "root", "/root");
    var rootRule = UserExecutionEligibilityRules.Evaluate(root, ServerMode.System);
    TestAssert.Assert(!rootRule.Available && rootRule.Reason == UserExecutionIneligibleReason.ReservedIdentity
        && rootRule.ReasonCode == ServerExecutionEligibilityReasons.ReservedIdentity,
        $"root must be refused as a reserved identity, but was reported as {rootRule.Reason}.");
    TestAssert.Assert(rootRule.Describe(root).Contains("uid is 1000", StringComparison.Ordinal),
        "A refused identity must be told how to proceed, not only that it was refused.");

    var nobody = new PlatformUserInfo("65534", "nobody", HostPlatformKind.Linux, "nobody", "/nonexistent");
    TestAssert.Assert(UserExecutionEligibilityRules.Evaluate(nobody, ServerMode.System).Reason
        == UserExecutionIneligibleReason.ReservedIdentity, "nobody must be refused as a reserved identity.");

    // The floor is the Server mode's, not the host's: below 1000 is refused in System Mode...
    var service = new PlatformUserInfo("999", "sshd", HostPlatformKind.Linux, "sshd", "/var/run/sshd");
    var serviceRule = UserExecutionEligibilityRules.Evaluate(service, ServerMode.System);
    TestAssert.Assert(serviceRule.Reason == UserExecutionIneligibleReason.SystemAccount
        && serviceRule.Describe(service).Contains("1000", StringComparison.Ordinal),
        $"A system account must be refused for the UID floor, but was reported as {serviceRule.Reason}.");

    // ...while a regular account on the same host stays eligible in System Mode.
    var regular = new PlatformUserInfo("1001", "nanami", HostPlatformKind.Linux, "Nanami", "/home/nanami");
    TestAssert.Assert(UserExecutionEligibilityRules.Evaluate(regular, ServerMode.System).Available,
        "A regular UID >= 1000 account must stay eligible in System Mode.");

    // A profile-less account has nowhere to execute, even though its UID is fine.
    var relativeHome = new PlatformUserInfo("1001", "nanami", HostPlatformKind.Linux, "Nanami", "home/nanami");
    TestAssert.Assert(UserExecutionEligibilityRules.Evaluate(relativeHome, ServerMode.System).Reason
        == UserExecutionIneligibleReason.UnverifiedHomeDirectory,
        "A home directory that is not absolute must be refused as unverifiable.");

    // Windows System Mode never accepts a domain account in place of a local profile.
    var domain = new PlatformUserInfo("S-1-5-21-1111111111-2222222222-3333333333-1001", @"CONTOSO\nanami",
        HostPlatformKind.Windows, "Nanami", @"C:\Users\nanami");
    TestAssert.Assert(UserExecutionEligibilityRules.Evaluate(domain, ServerMode.System).Reason
        == UserExecutionIneligibleReason.WindowsProfileRequired,
        "A non-local Windows account must be refused for the local-profile rule.");

    // The refusal a client actually receives: resolution throws its own code, never the boundary's.
    var users = new InMemoryUserRepository();
    var user = users.Add(new User
    {
        Id = Guid.NewGuid(), Username = "root", Platform = HostPlatformKind.Linux,
        PlatformIdentity = "0", CreatedAt = DateTimeOffset.UtcNow,
    });
    var events = new CapturingEventLogger();
    var resolver = new UserExecutionContextResolver(users,
        new CanonicalUserResolver(new UserExecutionIdentityProvider(root), users, new InMemoryAliasCredentialRepository(),
            new AuthSessionStore()), new UserExecutionMode(ServerMode.System), events);
    var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString())], "test"));
    UserExecutionProblemCode? refusal = null;
    string? detail = null;
    try { resolver.Resolve(principal); }
    catch (UserExecutionException exception) { refusal = exception.ProblemCode; detail = exception.Message; }
    TestAssert.Assert(refusal == UserExecutionProblemCode.IdentityNotEligible && detail is not null
        && detail.Contains("root", StringComparison.Ordinal),
        $"An ineligible identity must be refused with IdentityNotEligible and a named account, but got {refusal}.");
    // The client-facing message names the account so the user knows what was refused; the audit record
    // must not, and identifies the refusal by its stable code instead.
    TestAssert.Assert(events.Events.Count == 1 && events.Events[0].ProblemCode == "IdentityNotEligible"
        && events.Events[0].Action == "authorization.check"
        && !events.Events[0].Message.Contains("root", StringComparison.Ordinal),
        "A refused identity must be audited by code without writing the account name.");
}

internal static void VerifyXdgUserDirectoryResolution(string root)
{
    var home = Path.Combine(root, "localized-xdg-home");
    var configDirectory = Path.Combine(home, ".config");
    Directory.CreateDirectory(configDirectory);
    File.WriteAllText(Path.Combine(configDirectory, "user-dirs.dirs"), """
        XDG_DESKTOP_DIR="$HOME/桌面"
        XDG_DOWNLOAD_DIR="$HOME/下载"
        XDG_DOCUMENTS_DIR="$HOME/文档"
        XDG_PICTURES_DIR="/srv/相册"
        invalid=value
        """);

    var directories = RelaxKonOS.PrivilegedHelper.XdgUserDirectories.Read(home);
    TestAssert.Assert(directories["XDG_DESKTOP_DIR"] == Path.Combine(home, "桌面")
        && directories["XDG_DOWNLOAD_DIR"] == Path.Combine(home, "下载")
        && directories["XDG_DOCUMENTS_DIR"] == Path.Combine(home, "文档")
        && directories["XDG_PICTURES_DIR"] == "/srv/相册"
        && !directories.ContainsKey("invalid"),
        "XDG special-folder resolution must preserve localized and absolute user directory paths.");
}

internal static void VerifyUserExecutionContextContract()
{
    var account = new PlatformUserInfo("1001", "nanami", RelaxKonOS.Protocol.Common.HostPlatformKind.Linux,
        "Nanami", "/home/nanami");
    var identities = new UserExecutionIdentityProvider(account);
    var users = new InMemoryUserRepository();
    var user = users.Add(new User
    {
        Id = Guid.NewGuid(), Username = "nanami", Platform = RelaxKonOS.Protocol.Common.HostPlatformKind.Linux,
        PlatformIdentity = "1001", CreatedAt = DateTimeOffset.UtcNow,
    });
    var resolver = new UserExecutionContextResolver(users,
        new CanonicalUserResolver(identities, users, new InMemoryAliasCredentialRepository(), new AuthSessionStore()),
        new UserExecutionMode(ServerMode.System));
    var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString())], "test"));
    var context = resolver.Resolve(principal);
    TestAssert.Assert(context.Identity.StableIdentity == "1001" && context.Identity.CanonicalAccount == "nanami"
        && context.Identity.HomeDirectory == "/home/nanami", "User execution context is derived from the canonical server-side identity.");
    TestAssert.Assert(!typeof(UserExecutionRequest).GetProperties().Select(x => x.Name).Intersect(
        ["Password", "Token", "Jwt", "Executable", "Arguments", "Environment"], StringComparer.OrdinalIgnoreCase).Any(),
        "The user-execution contract exposes no credential or generic-command fields.");
    TestAssert.Assert(UserExecutionProtocol.MaximumRequestBytes > UserExecutionProtocol.MaximumFileContentBytes * 4L / 3
        && UserExecutionProtocol.MaximumResponseBytes > UserExecutionProtocol.MaximumResultBytes * 4L / 3,
        "User-execution envelope limits must accommodate their bounded base64 payloads.");
    TestAssert.Assert(UserExecutionProtocol.IsEligibleLinuxUserId(1000)
        && !UserExecutionProtocol.IsEligibleLinuxUserId(0)
        && !UserExecutionProtocol.IsEligibleLinuxUserId(999)
        && !UserExecutionProtocol.IsEligibleLinuxUserId(65534),
        "Linux user execution did not reject root, system, or nobody identities.");
    TestAssert.Assert(UserExecutionProtocol.WindowsPipeName("relaxkonos-privileged-helper")
            == "relaxkonos-privileged-helper-user"
        && UserExecutionProtocol.MaximumAuthenticatedPipeFrameBytes > UserExecutionProtocol.MaximumResponseBytes * 4L / 3,
        "The Windows user-execution pipe is distinct and large enough for its authenticated envelope.");

    var request = new UserExecutionRequest(context.Identity, UserExecutionOperationKind.FileListDirectory,
        Path: "/home/nanami", OperationId: Guid.NewGuid());
    var directoryKey = request with { Operation = UserExecutionOperationKind.GitDirectoryIdentity };
    var scan = directoryKey with { Operation = UserExecutionOperationKind.GitSearchDirectory, GitRootIdentity = "test-id", Offset = 0 };
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(scan, false)
        && UserExecutionRequestPolicy.IsValid(scan with { Offset = null }, false)
        && !UserExecutionRequestPolicy.IsValid(scan with { Offset = 65536 }, false)
        && !UserExecutionRequestPolicy.IsValid(scan with { Offset = -1 }, false)
        && !UserExecutionRequestPolicy.IsValid(scan with { Version = "1.14" }, false)
        && !UserExecutionRequestPolicy.IsValid(scan with { FileName = "file" }, false)
        && !UserExecutionRequestPolicy.IsValid(scan with { GitRootIdentity = null }, false),
        "Directory discovery requires a bounded offset and the expected identity.");
    var plainRequest = directoryKey with { Operation = UserExecutionOperationKind.GitPlainRevision };
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(plainRequest, false)
        && !UserExecutionRequestPolicy.IsValid(plainRequest with { Version = "1.13" }, false)
        && !UserExecutionRequestPolicy.IsValid(plainRequest with { GitArguments = ["init"] }, false)
        && !UserExecutionRequestPolicy.IsValid(plainRequest with { FileName = ".git" }, false),
        "Only a directory path can be supplied for ordinary-directory inspection.");
    var revisions = directoryKey with { Operation = UserExecutionOperationKind.GitFileRevisions, GitRootIdentity = "root", GitPaths = ["src/a", "b"] };
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(revisions, false)
        && !UserExecutionRequestPolicy.IsValid(revisions with { Version = "1.15" }, false)
        && !UserExecutionRequestPolicy.IsValid(revisions with { GitPaths = [".git/index"] }, false)
        && !UserExecutionRequestPolicy.IsValid(revisions with { GitPaths = ["../a"] }, false)
        && !UserExecutionRequestPolicy.IsValid(revisions with { GitPaths = ["a", "a"] }, false)
        && !UserExecutionRequestPolicy.IsValid(revisions with { GitPaths = Enumerable.Range(0, 33).Select(i => $"f{i}").ToArray() }, false)
        && !UserExecutionRequestPolicy.IsValid(revisions with { GitArguments = ["status"] }, false)
        && !UserExecutionRequestPolicy.IsValid(directoryKey with { GitPaths = ["a"] }, false),
        "File revisions accept only bounded distinct relative paths under a verified worktree.");
    var textRead = directoryKey with { Operation = UserExecutionOperationKind.GitTextRead, FileName = "src/Main.cs", GitRootIdentity = "test-id" };
    var textWrite = textRead with { Operation = UserExecutionOperationKind.GitTextWrite, ExpectedSha256 = new string('a', 64), ContentBase64 = "" };
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(textRead, false) && UserExecutionRequestPolicy.IsValid(textWrite, false)
        && !UserExecutionRequestPolicy.IsValid(textRead with { ContentBase64 = "" }, false)
        && !UserExecutionRequestPolicy.IsValid(textWrite with { ExpectedSha256 = "deleted" }, false)
        && !UserExecutionRequestPolicy.IsValid(textWrite with { GitRootIdentity = null }, false)
        && !UserExecutionRequestPolicy.IsValid(textWrite with { FileName = "../outside" }, false)
        && !UserExecutionRequestPolicy.IsValid(textRead with { FileName = ".git/config" }, false)
        && !UserExecutionRequestPolicy.IsValid(directoryKey with { GitRootIdentity = "unexpected" }, false)
        && !UserExecutionRequestPolicy.IsValid(textWrite with { Version = "1.12" }, false),
        "Git text I/O requires a dedicated root-bound request with an existing version for writes.");
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(directoryKey, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(directoryKey with { Version = "1.11" }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(directoryKey with { GitArguments = ["status"] }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(directoryKey with { Path = null }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(directoryKey with { Overwrite = true }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(directoryKey, terminal: true),
        "Git directory identity requires a path-only request on the current user execution channel.");
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(request, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(request with { FileName = "ignored.txt" }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(request with { Overwrite = true }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(request with { OperationId = Guid.Empty }, terminal: false),
        "User-execution request policy accepted an unrelated field, overwrite flag, or empty operation id.");

    var terminalOperationId = Guid.NewGuid();
    var terminalRequest = new UserExecutionRequest(context.Identity, UserExecutionOperationKind.TerminalStart,
        Path: "/home/nanami", TerminalShell: "bash", TerminalColumns: 80, TerminalRows: 24,
        TerminalWidthPixels: 0, TerminalHeightPixels: 0, OperationId: terminalOperationId,
        Correlation: CorrelationContext.Create(terminalOperationId, "user.execution"));
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(terminalRequest, terminal: true)
        && terminalRequest.Correlation?.IsValid() == true,
        "A Linux user-terminal request must carry a valid allowlisted correlation context.");

    // Resumable upload staging reaches the effective user through the same closed channel: an append
    // must state the confirmed offset and the exact byte count, and no other operation may carry them.
    var stagingPath = "/home/nanami/.big.iso.9f2c1a.rkup";
    var stagingAppend = new UserExecutionRequest(context.Identity, UserExecutionOperationKind.FileAppendStaging,
        Path: stagingPath, Offset: 0, ExpectedBytes: 4, ContentBase64: "AAAA", OperationId: Guid.NewGuid());
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(stagingAppend, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingAppend with { Offset = null }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingAppend with { Offset = -1 }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingAppend with { ExpectedBytes = null }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingAppend with { ExpectedBytes = -1 }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingAppend with { ContentBase64 = null }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingAppend with { DestinationPath = "/home/nanami/big.iso" }, terminal: false),
        "A staging append must require its confirmed offset, exact byte count, and chunk, and nothing else.");
    TestAssert.Assert(!UserExecutionRequestPolicy.IsValid(request with { Offset = 0, ExpectedBytes = 4 }, terminal: false),
        "Offset arithmetic must be rejected on operations that do not append a staging chunk.");
    var stagingCreate = new UserExecutionRequest(context.Identity, UserExecutionOperationKind.FileCreateStaging,
        Path: stagingPath, OperationId: Guid.NewGuid());
    var stagingCommit = new UserExecutionRequest(context.Identity, UserExecutionOperationKind.FileCommitStaging,
        Path: stagingPath, DestinationPath: "/home/nanami/big.iso", OperationId: Guid.NewGuid());
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(stagingCreate, terminal: false)
        && UserExecutionRequestPolicy.IsValid(new UserExecutionRequest(context.Identity,
            UserExecutionOperationKind.FileGetStagingLength, Path: stagingPath, OperationId: Guid.NewGuid()),
            terminal: false)
        && UserExecutionRequestPolicy.IsValid(new UserExecutionRequest(context.Identity,
            UserExecutionOperationKind.FileDeleteStaging, Path: stagingPath, OperationId: Guid.NewGuid()),
            terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingCreate with { Offset = 0 }, terminal: false),
        "Staging operations other than an append must not carry offset arithmetic.");
    TestAssert.Assert(UserExecutionRequestPolicy.IsValid(stagingCommit, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingCommit with { DestinationPath = null }, terminal: false)
        && !UserExecutionRequestPolicy.IsValid(stagingCommit with { ContentBase64 = "AAAA" }, terminal: false),
        "A staging commit must name its destination and must not carry content.");
    var systemResult = new DirectUserExecutionService(new UserExecutionMode(ServerMode.System)).Validate(context, request);
    TestAssert.Assert(!systemResult.Success && systemResult.ProblemCode == UserExecutionProblemCode.HelperUnavailable,
        "System Mode user execution fails closed until its dedicated Helper is available.");
    var mismatched = new DirectUserExecutionService(new UserExecutionMode(ServerMode.System)).Validate(context,
        request with { Identity = context.Identity with { StableIdentity = "1002" } });
    TestAssert.Assert(!mismatched.Success && mismatched.ProblemCode == UserExecutionProblemCode.IdentityMismatch,
        "User execution refuses a caller-substituted stable OS identity.");

    using var terminalFrames = new MemoryStream();
    UserTerminalStreamProtocol.WriteInput(terminalFrames, "hello"u8);
    UserTerminalStreamProtocol.WriteResize(terminalFrames, 120, 40, 1440, 900);
    UserTerminalStreamProtocol.WriteClose(terminalFrames);
    terminalFrames.Position = 0;
    var inputFrame = UserTerminalStreamProtocol.ReadAsync(terminalFrames).AsTask().GetAwaiter().GetResult();
    var resizeFrame = UserTerminalStreamProtocol.ReadAsync(terminalFrames).AsTask().GetAwaiter().GetResult();
    var closeFrame = UserTerminalStreamProtocol.ReadAsync(terminalFrames).AsTask().GetAwaiter().GetResult();
    TestAssert.Assert(inputFrame is { Kind: UserTerminalFrameKind.Input, Input: not null }
        && Encoding.UTF8.GetString(inputFrame.Input) == "hello", "Terminal input framing changed user bytes.");
    TestAssert.Assert(resizeFrame is { Kind: UserTerminalFrameKind.Resize, Columns: 120, Rows: 40,
            WidthPixels: 1440, HeightPixels: 900 }, "Terminal resize framing lost PTY dimensions.");
    TestAssert.Assert(closeFrame?.Kind == UserTerminalFrameKind.Close,
        "Terminal close framing did not preserve the closed control operation.");

    TestAssert.Assert(UserExecutionGitPolicy.IsAllowed(["status", "--porcelain=v2"])
        && UserExecutionGitPolicy.IsAllowed(["--literal-pathspecs", "add", "--", "file.txt"])
        && UserExecutionGitPolicy.IsAllowed(["config", "--get", "branch.main.remote"]),
        "Helper Git policy rejected a command used by the Server Git domain.");
    string[] gitDomainCommands = ["add", "branch", "cat-file", "checkout", "cherry-pick", "commit", "diff",
        "diff-tree", "fetch", "for-each-ref", "init", "log", "ls-files", "merge", "merge-base", "pull", "push", "rebase",
        "remote", "reset", "restore", "revert", "rev-list", "rev-parse", "rm", "show", "show-ref", "status", "symbolic-ref", "update-ref"];
    TestAssert.Assert(gitDomainCommands.All(command => UserExecutionGitPolicy.IsAllowed([command])),
        "Helper Git policy is missing a Server Git domain subcommand.");
    TestAssert.Assert(!UserExecutionGitPolicy.IsAllowed(["-c", "alias.run=!sh", "run"])
        && !UserExecutionGitPolicy.IsAllowed(["config", "core.sshCommand", "sh"])
        && !UserExecutionGitPolicy.IsAllowed(["fetch", "--upload-pack=/tmp/run", "origin"])
        && !UserExecutionGitPolicy.IsAllowed(["diff", "--ext-diff"])
        && !UserExecutionGitPolicy.IsAllowed(["remote", "add", "origin", "ext::sh -c run"]),
        "Helper Git policy accepted configuration or options that can name an external command.");
}

/// <summary>
/// The whole request-scoped file API must fail closed while the effective-user channel has no
/// Helper: no operation may fall back to the Server service account. Windows ships with the
/// impersonation capability gate closed, so this is the production path on that host.
/// </summary>
internal static async Task VerifyUserExecutionFailsClosedAsync()
{
    var platform = OperatingSystem.IsWindows() ? HostPlatformKind.Windows : HostPlatformKind.Linux;
    var account = platform == HostPlatformKind.Windows
        ? new PlatformUserInfo("S-1-5-21-100-100-100-1001", Environment.MachineName + "\\nanami", platform, "Nanami", @"C:\Users\nanami")
        : new PlatformUserInfo("1001", "nanami", platform, "Nanami", "/home/nanami");
    var identities = new UserExecutionIdentityProvider(account);
    var users = new InMemoryUserRepository();
    var user = users.Add(new User
    {
        Id = Guid.NewGuid(), Username = account.Username, Platform = platform,
        PlatformIdentity = account.Uid, CreatedAt = DateTimeOffset.UtcNow,
    });
    var mode = new UserExecutionMode(ServerMode.System);
    var resolver = new UserExecutionContextResolver(users,
        new CanonicalUserResolver(identities, users, new InMemoryAliasCredentialRepository(), new AuthSessionStore()), mode);
    var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString())], "test"));
    var files = new UserExecutionFileService(new LocalFileService(mode), resolver,
        new DisabledUserExecutionTransport(), mode,
        new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = principal } },
        new TestHostFileAuthorizationService(), null!);

    var home = account.HomeDirectory!;
    (string Name, Func<object?> Invoke)[] operations =
    [
        ("listing", () => files.GetDirectory(home)),
        ("special locations", () => files.GetSpecialLocations()),
        ("metadata", () => files.GetInfo(home)),
        ("read", () => files.OpenRead(Path.Combine(home, "file.txt"))),
        ("create directory", () => { files.CreateDirectory(Path.Combine(home, "new")); return null; }),
        ("delete", () => { files.Delete(Path.Combine(home, "file.txt")); return null; }),
        // Staging is the resumable-upload route into the same channel, so it must fail closed too. The
        // two members that are best-effort by contract (length, cleanup) are covered by their own
        // assertions instead of this list.
        ("create staging", () => { files.CreateStagingFile(Path.Combine(home, ".big.iso.9f2c1a.rkup")); return null; }),
        ("append staging", () => files.AppendStagingAsync(Path.Combine(home, ".big.iso.9f2c1a.rkup"), 0, 4,
            new MemoryStream([1, 2, 3, 4])).GetAwaiter().GetResult()),
        ("commit staging", () => files.CommitStagingFile(Path.Combine(home, ".big.iso.9f2c1a.rkup"),
            Path.Combine(home, "big.iso"))),
    ];
    var accepted = new List<string>();
    var unexpectedProblems = new List<string>();
    foreach (var operation in operations)
    {
        try { operation.Invoke(); accepted.Add(operation.Name); }
        catch (UserExecutionException exception) when (exception.ProblemCode == UserExecutionProblemCode.HelperUnavailable) { }
        catch (UserExecutionException exception) { unexpectedProblems.Add($"{operation.Name}: {exception.ProblemCode}"); }
    }
    TestAssert.Assert(accepted.Count == 0,
        "Every file operation must fail closed while the effective-user channel has no Helper, but these were served: "
        + string.Join(", ", accepted));
    TestAssert.Assert(unexpectedProblems.Count == 0,
        "A disabled user-execution channel must preserve HelperUnavailable, but received: "
        + string.Join(", ", unexpectedProblems));

    var disabled = await new DisabledUserExecutionTransport().ExecuteAsync(new UserExecutionRequest(
        new UserExecutionIdentity(platform, account.Uid, account.Username, home),
        UserExecutionOperationKind.FileListDirectory, Path: home, OperationId: Guid.NewGuid()));
    TestAssert.Assert(!disabled.Success && disabled.ProblemCode == UserExecutionProblemCode.HelperUnavailable,
        "A disabled user-execution channel must report HelperUnavailable instead of succeeding.");
}

/// <summary>
/// The local-identity backend lets a workstation run ordinary user operations without installing the
/// platform service, and it is allowed to act only as the account the Server already runs as. Both
/// halves are asserted here: the configuration may not select it silently or in Production, and the
/// identity guard must refuse a different account rather than degrade into running as the Server.
/// </summary>
internal static async Task VerifyUserExecutionBackendSelectionAsync()
{
    var development = new TestHostEnvironment(Directory.GetCurrentDirectory());
    var production = new TestHostEnvironment(Directory.GetCurrentDirectory()) { EnvironmentName = Environments.Production };
    UserExecutionBackend Read(string? configured, IHostEnvironment environment) => UserExecutionBackendResolver.Resolve(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [UserExecutionBackendResolver.ConfigurationKey] = configured,
        }).Build(), environment);

    TestAssert.Assert(Read(null, development) == UserExecutionBackend.Helper,
        "Ordinary user operations must default to the installed Helper rather than to an in-process fallback.");
    TestAssert.Assert(Read("helper", production) == UserExecutionBackend.Helper
        && Read("disabled", production) == UserExecutionBackend.Disabled,
        "The Helper and disabled backends must stay valid deployment choices in every environment.");
    TestAssert.Assert(Read("local-identity", development) == UserExecutionBackend.LocalIdentity,
        "The local-identity backend must be selectable for local debugging.");
    TestAssert.Assert(Throws(() => Read("local-identity", production)),
        "The local-identity backend must be refused in Production instead of quietly running without the boundary.");
    TestAssert.Assert(Throws(() => Read("passthrough", development)),
        "An unknown user-execution backend must fail at startup instead of falling back to a default.");

    var mode = new UserExecutionMode(ServerMode.System);
    var transport = new LocalIdentityUserExecutionTransport(new LocalFileService(mode),
        NullLogger<LocalIdentityUserExecutionTransport>.Instance);

    // A silent skip here would leave the positive half of the guard unverified on exactly the host
    // that matters. Both platforms this Server supports must expose a readable process identity.
    var stableIdentity = ServerProcessIdentity.CurrentStableIdentity()
        ?? throw new InvalidOperationException("Backend selection checks require a readable process identity.");
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    TestAssert.Assert(home.Length > 0, "Backend selection checks require a resolved user profile path.");
    var platform = OperatingSystem.IsWindows() ? HostPlatformKind.Windows : HostPlatformKind.Linux;
    var self = new UserExecutionIdentity(platform, stableIdentity, Environment.UserName, home);
    var accepted = await transport.ExecuteAsync(new UserExecutionRequest(self,
        UserExecutionOperationKind.FileGetSpecialLocations, OperationId: Guid.NewGuid()));
    TestAssert.Assert(accepted.Success && !string.IsNullOrWhiteSpace(accepted.OutputBase64),
        $"The local-identity backend must serve the Server's own account, but returned {accepted.ProblemCode}.");

    // Every operation the in-process backend can serve must pass the same guard, so a different
    // account is refused by the transport itself rather than by one endpoint's own check.
    var foreignHome = OperatingSystem.IsWindows() ? @"C:\Users\nanami" : "/home/nanami";
    var foreign = OperatingSystem.IsWindows()
        ? new UserExecutionIdentity(HostPlatformKind.Windows, "S-1-5-21-1111111111-2222222222-3333333333-1001",
            Environment.MachineName + "\\nanami", foreignHome)
        : new UserExecutionIdentity(HostPlatformKind.Linux, "4294967294", "nanami", foreignHome);
    var foreignFile = Path.Combine(foreignHome, "file.txt");
    (string Name, Func<Task<UserExecutionResult>> Invoke)[] refused =
    [
        ("special locations", () => transport.ExecuteAsync(new UserExecutionRequest(foreign,
            UserExecutionOperationKind.FileGetSpecialLocations, OperationId: Guid.NewGuid()))),
        ("listing", () => transport.ExecuteAsync(new UserExecutionRequest(foreign,
            UserExecutionOperationKind.FileListDirectory, Path: foreignHome, OperationId: Guid.NewGuid()))),
        ("read", () => transport.ExecuteAsync(new UserExecutionRequest(foreign,
            UserExecutionOperationKind.FileRead, Path: foreignFile, Offset: 0, ExpectedBytes: 0, OperationId: Guid.NewGuid()))),
        ("write", () => transport.ExecuteAsync(new UserExecutionRequest(foreign,
            UserExecutionOperationKind.FileWrite, Path: foreignFile,
            ContentBase64: Convert.ToBase64String([1, 2, 3]), OperationId: Guid.NewGuid()))),
        ("delete", () => transport.ExecuteAsync(new UserExecutionRequest(foreign,
            UserExecutionOperationKind.FileDelete, Path: foreignFile, OperationId: Guid.NewGuid()))),
    ];
    var served = new List<string>();
    foreach (var operation in refused)
    {
        var result = await operation.Invoke();
        if (result.Success) served.Add(operation.Name);
        else if (result.ProblemCode != UserExecutionProblemCode.IdentityNotExecutable)
            served.Add($"{operation.Name}:{result.ProblemCode}");
    }
    TestAssert.Assert(served.Count == 0,
        "The local-identity backend must refuse another account with IdentityNotExecutable, but these ran or reported "
        + "something else: " + string.Join(", ", served));
}

/// <summary>Windows ships a dedicated, ACL-restricted user-execution pipe that must stay separate from the
/// administrator pipe and refuse to run when the Helper, the pipe name or the machine secret is
/// unusable. None of these paths may reach the privileged channel.
/// </summary>
internal static async Task VerifyWindowsUserExecutionTransportAsync()
{
    if (!OperatingSystem.IsWindows()) return;
    var pipeName = "relaxkonos-user-execution-test-" + Guid.NewGuid().ToString("N");
    var secret = Convert.ToBase64String(new byte[32]);
    var identity = new UserExecutionIdentity(HostPlatformKind.Windows, "S-1-5-21-100-100-100-1001",
        Environment.MachineName + "\\nanami", @"C:\Users\nanami");
    var request = new UserExecutionRequest(identity, UserExecutionOperationKind.FileListDirectory,
        Path: identity.HomeDirectory, OperationId: Guid.NewGuid());

    var missingHelper = await ExecuteAsync(new PrivilegedHelperOptions
    { PipeName = pipeName, SharedSecret = secret, TimeoutSeconds = 2 }, request);
    TestAssert.Assert(!missingHelper.Success
        && missingHelper.ProblemCode is UserExecutionProblemCode.HelperUnavailable or UserExecutionProblemCode.TimedOut,
        $"A missing Windows user-execution Helper must fail closed on the user pipe; got {missingHelper.ProblemCode}.");

    var unusableSecret = await ExecuteAsync(new PrivilegedHelperOptions
    { PipeName = pipeName, SharedSecret = Convert.ToBase64String(new byte[8]), TimeoutSeconds = 2 },
        request with { OperationId = Guid.NewGuid() });
    TestAssert.Assert(!unusableSecret.Success && unusableSecret.ProblemCode == UserExecutionProblemCode.HelperUnavailable,
        "An unusable machine secret must fail closed before the Server opens a user-execution pipe.");

    var unconfiguredPipe = await ExecuteAsync(new PrivilegedHelperOptions
    { PipeName = " ", SharedSecret = secret, TimeoutSeconds = 2 }, request with { OperationId = Guid.NewGuid() });
    TestAssert.Assert(!unconfiguredPipe.Success && unconfiguredPipe.ProblemCode == UserExecutionProblemCode.HelperUnavailable,
        "An unconfigured pipe name must fail closed instead of probing another pipe.");

    static Task<UserExecutionResult> ExecuteAsync(PrivilegedHelperOptions options, UserExecutionRequest request)
        => new WindowsNamedPipeUserExecutionTransport(options,
            NullLogger<WindowsNamedPipeUserExecutionTransport>.Instance).ExecuteAsync(request);
}

/// <summary>
/// Exercises the installed LocalSystem Helper's user pipe with an ordinary local account. The
/// caller must be an administrator solely to read the machine-secret configuration; the request
/// itself executes under the supplied account's fresh S4U token.
/// </summary>
internal static async Task VerifyInstalledWindowsUserExecutionAsync(string helperConfigPath,
    UserExecutionIdentity identity)
{
    TestAssert.Assert(OperatingSystem.IsWindows(), "Installed Windows user-execution verification requires Windows.");
    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(helperConfigPath));
    var config = document.RootElement;
    TestAssert.Assert(config.TryGetProperty("enableWindowsUserExecution", out var enabled) && enabled.GetBoolean(),
        "The installed Helper did not enable Windows user execution.");
    var options = new PrivilegedHelperOptions
    {
        PipeName = config.GetProperty("pipeName").GetString()!,
        SharedSecret = config.GetProperty("sharedSecret").GetString()!,
        TimeoutSeconds = 30,
    };
    var transport = new WindowsNamedPipeUserExecutionTransport(options,
        NullLogger<WindowsNamedPipeUserExecutionTransport>.Instance);
    var special = await transport.ExecuteAsync(new UserExecutionRequest(identity,
        UserExecutionOperationKind.FileGetSpecialLocations, OperationId: Guid.NewGuid()));
    TestAssert.Assert(special.Success, $"Installed user-execution Helper rejected special-location enumeration: {special.ProblemCode}.");
    var locations = JsonSerializer.Deserialize<IReadOnlyList<SpecialLocationDto>>(
        Convert.FromBase64String(special.OutputBase64!), RelaxKonOsJsonOptions.Default);
    TestAssert.Assert(locations?.Any(location => location.Kind == SpecialFolderKind.Home
        && string.Equals(location.Path, identity.HomeDirectory, StringComparison.OrdinalIgnoreCase)) == true,
        "Installed user-execution Helper did not return the impersonated account's home directory.");

    var listing = await transport.ExecuteAsync(new UserExecutionRequest(identity,
        UserExecutionOperationKind.FileListDirectory, Path: identity.HomeDirectory, OperationId: Guid.NewGuid()));
    TestAssert.Assert(listing.Success, $"Installed user-execution Helper rejected home-directory enumeration: {listing.ProblemCode}.");
    var git = await transport.ExecuteAsync(new UserExecutionRequest(identity,
        UserExecutionOperationKind.GitExecute, Path: identity.HomeDirectory, GitArguments: ["--version"], OperationId: Guid.NewGuid()));
    TestAssert.Assert(git.Success, $"Installed user-execution Helper rejected Git: {git.ProblemCode}.");
    using var gitResult = JsonDocument.Parse(Convert.FromBase64String(git.OutputBase64!));
    TestAssert.Assert(gitResult.RootElement.GetProperty("success").GetBoolean()
        && gitResult.RootElement.GetProperty("output").GetString()!.StartsWith("git version", StringComparison.Ordinal),
        "Installed Helper did not run Git under the supplied account.");
}

internal static async Task VerifyUserExecutionTransportLifecycleAsync(string root)
{
    if (!OperatingSystem.IsLinux()) return;
    var fakeSudo = Path.Combine(root, "fake-user-execution-sudo");
    var fakeHelper = Path.Combine(root, "fake-user-execution-helper");
    await File.WriteAllTextAsync(fakeSudo, "#!/bin/sh\nexec /bin/sleep 30\n");
    await File.WriteAllTextAsync(fakeHelper, "placeholder");
    File.SetUnixFileMode(fakeSudo, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var identity = new UserExecutionIdentity(HostPlatformKind.Linux, "1001", "nanami", "/home/nanami");
    var request = new UserExecutionRequest(identity, UserExecutionOperationKind.FileGetSpecialLocations,
        OperationId: Guid.NewGuid());

    var cancelledTransport = new LinuxUserExecutionTransport(new PrivilegedHelperOptions
    {
        SudoPath = fakeSudo,
        HelperPath = fakeHelper,
        TimeoutSeconds = 30,
    }, NullLogger<LinuxUserExecutionTransport>.Instance);
    using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
    {
        var cancelled = false;
        try { await cancelledTransport.ExecuteAsync(request, cancellation.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        TestAssert.Assert(cancelled, "User-execution cancellation did not stop and surface the cancelled Helper request.");
    }

    var timeoutTransport = new LinuxUserExecutionTransport(new PrivilegedHelperOptions
    {
        SudoPath = fakeSudo,
        HelperPath = fakeHelper,
        TimeoutSeconds = 1,
    }, NullLogger<LinuxUserExecutionTransport>.Instance);
    var timedOut = await timeoutTransport.ExecuteAsync(request with { OperationId = Guid.NewGuid() });
    TestAssert.Assert(!timedOut.Success && timedOut.ProblemCode == UserExecutionProblemCode.TimedOut,
        "User-execution timeout did not terminate the Helper with the stable TimedOut result.");
}

private sealed class UserExecutionMode(ServerMode mode) : IServerModeResolver
{
    public ServerMode Mode { get; } = mode;
    public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
    public bool Supports(ServerHostFeature feature) => false;
}

/// <summary>Captures audit events so a test can assert on what the record does and does not contain.</summary>
private sealed class CapturingEventLogger : IEventLogger
{
    public List<ObservabilityEvent> Events { get; } = [];
    public void Write(ObservabilityEvent entry) => Events.Add(entry);
}

/// <summary>True when the configuration was rejected outright, as opposed to silently defaulted.</summary>

private sealed class UserExecutionIdentityProvider(PlatformUserInfo account) : IIdentityProvider
{
    public CredentialVerifyResult Verify(string username, string password) => CredentialVerifyResult.Failed("not used", CredentialError.Unknown);
    public PlatformUserInfo GetUserInfo(string username) => account;
    public IdentityLookup Lookup(string identifier) => identifier == account.Username
        ? new(IdentityLookupStatus.Found, account) : new(IdentityLookupStatus.NotFound);
    public IdentityLookup LookupIdentity(string identity) => identity == account.Uid
        ? new(IdentityLookupStatus.Found, account) : new(IdentityLookupStatus.NotFound);
    public AliasEligibility CheckAliasEligibility(PlatformUserInfo identity) => new(true);
}
}
