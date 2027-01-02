using RelaxKonOS.ServerModule.Git.Contracts;
using RelaxKonOS.ServerModule.Git;
using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.UserExecution;

var root = Directory.CreateTempSubdirectory("rk-git-workspace-").FullName;
var git = new HostGitCli().ResolveGitPath() ?? throw new Exception("Git is required.");
var factory = new Factory(new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite($"Data Source={Path.Combine(root, "git.sqlite")};Pooling=False").Options);
await using (var db = factory.CreateDbContext())
{
    await db.Database.EnsureCreatedAsync();
    if (await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name = 'git_repositories'").SingleAsync() != 0)
        throw new Exception("A fresh Git workspace created the legacy registration table");
}
using var scopes = new ServiceCollection().BuildServiceProvider();
var http = new Microsoft.AspNetCore.Http.HttpContextAccessor();
var service = new LocalGitRepositoryService(new(() => new HostGitCredentialStore(factory, new Microsoft.AspNetCore.Http.HttpContextAccessor())), new HostGitCli(), new EphemeralDataProtectionProvider(), NullLogger<LocalGitRepositoryService>.Instance,
            new HostGitRepositoryAccess(scopes.GetRequiredService<IServiceScopeFactory>(), DispatchProxy.Create<IUserExecutionTransport, RejectProxy>(), new UserMode(), new UserExecutionBackendSelection(UserExecutionBackend.Helper), http));
var user = Guid.NewGuid();
http.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", user.ToString())], "test")) };
var consoleScope = new GitConsoleScope(Guid.NewGuid().ToString());
http.HttpContext.Features.Set(consoleScope);
var count = 0;
void Check(bool result, string message) { if (!result) throw new Exception(message); Console.WriteLine($"PASS GIT WORKSPACE {++count}: {message}"); }
async Task<string> Run(string dir, params string[] args)
{
    using var process = new Process { StartInfo = new(git) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
    UserExecutionGitPolicy.ApplySafeEnvironment(process.StartInfo, args);
    foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
    process.Start(); var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    var text = await output; if (process.ExitCode != 0) throw new Exception(await error);
    return text.TrimEnd('\r', '\n');
}
async Task Reject(Func<Task> action, string name)
{
    try { await action(); }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Check(true, name); return; }
    throw new Exception("Expected rejection: " + name);
}
async Task<(string Path, GitWorktreeTarget Id)> Setup(string name)
{
    var path = Path.Combine(root, name); Directory.CreateDirectory(path);
    await Run(path, "init", "-b", "main");
    await Run(path, "config", "user.name", "Workspace Tests");
    await Run(path, "config", "user.email", "test@example.invalid");
    await Run(path, "config", "core.autocrlf", "false");
    await File.WriteAllTextAsync(Path.Combine(path, "file.txt"), "base\n");
    await Run(path, "add", "."); await Run(path, "commit", "-m", "base");
    return (path, await GitRegistrationChecks.BindAsync(service, path, user));
}
var (undoPath, undoId) = await Setup("undo");
var parentSha = await Run(undoPath, "rev-parse", "HEAD");
await File.WriteAllTextAsync(Path.Combine(undoPath, "file.txt"), "pending");
await Run(undoPath, "commit", "-am", "second");
var undoHead = await Run(undoPath, "rev-parse", "HEAD");
var undoRequest = new GitResetRequest("HEAD^", "soft", undoHead, "main");
await Run(undoPath, "checkout", "-b", "other");
Check(!(await service.ResetAsync(undoId, (await service.GetStatusAsync(undoId, user)).WorkspaceRevision!, user, undoRequest)).Success && await Run(undoPath, "rev-parse", "HEAD") == undoHead,
    "Reset rejects a different branch at the same commit");
await Run(undoPath, "checkout", "main");
Check(!(await service.ResetAsync(undoId, (await service.GetStatusAsync(undoId, user)).WorkspaceRevision!, user, undoRequest with { ExpectedHead = parentSha })).Success &&
    await Run(undoPath, "rev-parse", "HEAD") == undoHead, "Reset rejects a stale commit on the same branch");
Check((await service.ResetAsync(undoId, (await service.GetStatusAsync(undoId, user)).WorkspaceRevision!, user, undoRequest)).Success && await Run(undoPath, "rev-parse", "HEAD") == parentSha &&
    (await Run(undoPath, "diff", "--cached")).Contains("+pending"), "Confirmed undo preserves staged content");
var native = Directory.CreateDirectory(Path.Combine(root, "原生 worktree")).FullName;
await Run(native, "init", "-b", "new-branch");
var sub = Directory.CreateDirectory(Path.Combine(native, "child folder")).FullName;
var empty = await service.DiscoverAsync(sub, user, default);
Check(empty.Tree is { Branch: "new-branch", Commit: null } && empty.Tree.Root == native,
    "Subdirectory resolves to an unborn branch without registration");
Check((await service.DiscoverAsync(sub, user, default)).Tree is { Commit: null, Branch: "new-branch" },
    "Native probe opens an unregistered directory");
Check((await service.DiscoverAsync(native, Guid.NewGuid(), default)).Problem == "git.identity_mismatch",
    "Rejects a mismatched caller");
var bare = Path.Combine(root, "bare.git");
await Run(root, "init", "--bare", bare);
Check((await service.DiscoverAsync(bare, user, default)).Problem == "git.bare_repository", "Bare repository is not an empty folder");
await Run(native, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "--allow-empty", "-m", "initial");
var nativeLinked = Path.Combine(root, "linked tree");
await Run(native, "worktree", "add", "--detach", nativeLinked, "HEAD");
var mainTree = (await service.DiscoverAsync(sub, user, default)).Tree!;
var originalKey = GitDirectoryIdentity.Read(sub);
Check(originalKey == GitDirectoryIdentity.Read(sub + Path.DirectorySeparatorChar)
    && originalKey != GitDirectoryIdentity.Read(native), "Directory identity distinguishes parent and normalizes final separator");
Directory.Move(sub, sub + ".held");
Directory.CreateDirectory(sub);
Check(GitDirectoryIdentity.Read(sub) != originalKey && GitDirectoryIdentity.Read(sub + ".held") == originalKey,
    "Directory identity tracks the original entity after replacement at the same path");
try
{
    GitDirectoryIdentity.Read(Path.Combine(native, ".git", "HEAD"));
    throw new Exception("A file cannot supply a Git directory lock key.");
}
catch (IOException) { Check(true, "Rejects a regular file as directory identity"); }
var linkedTree = (await service.DiscoverAsync(nativeLinked, user, default)).Tree!;
Check(linkedTree.Branch is null && linkedTree.Commit != null && linkedTree.Commit == mainTree.Commit
    && linkedTree.Root == nativeLinked && linkedTree.CommonDirectory == mainTree.CommonDirectory
    && linkedTree.GitDirectory != mainTree.GitDirectory, "Detached linked tree preserves distinct admin and shared common directory");
await Run(native, "config", "user.name", "Test");
await Run(native, "config", "user.email", "test@example.invalid");
await WorktreeSessionChecks.RunAsync(native, sub, nativeLinked, user, http, Check);
var siblingHost = new HostGitRepositoryAccess(scopes.GetRequiredService<IServiceScopeFactory>(),
    DispatchProxy.Create<IUserExecutionTransport, RejectProxy>(), new UserMode(),
    new UserExecutionBackendSelection(UserExecutionBackend.Helper), http);
var commonId = GitDirectoryIdentity.Read(mainTree.CommonDirectory);
var mainId = GitDirectoryIdentity.Read(mainTree.Root);
var linkedId = await GitRegistrationChecks.BindAsync(service, nativeLinked, user);
using (var lease = await siblingHost.AcquireWriteAsync(commonId, mainId, commonId, default))
{
    Check(lease != null && (await service.CreateTagAsync(linkedId, (await service.GetStatusAsync(linkedId, user)).WorkspaceRevision!, user, new("blocked"))).Operation == "busy",
        "An independent host instance blocks tag creation in a linked worktree sharing common refs");
    using var cancel = new CancellationTokenSource();
    var waiting = siblingHost.AcquireWriteAsync("different-common", mainId, commonId, cancel.Token);
    cancel.Cancel();
    try { using var unexpected = await waiting; throw new Exception("Cancellation was ignored"); }
    catch (OperationCanceledException) { }
    using var released = await siblingHost.AcquireWriteAsync("different-common", "other-root", "other-admin", default);
    Check(released != null, "Cancelled waiter releases its already acquired common lock");
}
Check((await service.CreateTagAsync(linkedId, (await service.GetStatusAsync(linkedId, user)).WorkspaceRevision!, user, new("blocked"))).Success,
    "Blocked tag was never created and retry succeeds after disposal");

File.WriteAllText(Path.Combine(native, ".git", "refs", "heads", "new-branch"), new string('a', 40) + "\n");
Check((await service.DiscoverAsync(native, user, default)).Problem == "git.invalid_head",
    "An existing ref pointing at a missing object is not an unborn branch");
var (path, id) = await Setup("workspace");
var indexPath = Path.Combine(path, ".git", "index");
var indexBytes = File.ReadAllBytes(indexPath);
var indexTime = File.GetLastWriteTimeUtc(indexPath);
File.SetLastWriteTimeUtc(Path.Combine(path, "file.txt"), indexTime.AddMinutes(-5));
Check(string.IsNullOrEmpty(await Run(path, "status", "--porcelain=v2", "-uall"))
    && indexBytes.SequenceEqual(File.ReadAllBytes(indexPath)) && indexTime == File.GetLastWriteTimeUtc(indexPath),
    "Clean status does not refresh stale index timestamps");
var inspectStart = new ProcessStartInfo(git);
inspectStart.Environment["GIT_DIR"] = root;
inspectStart.Environment["GIT_INDEX_FILE"] = indexPath;
inspectStart.Environment["GIT_CONFIG_PARAMETERS"] = "inherited";
UserExecutionGitPolicy.ApplySafeEnvironment(inspectStart, ["rev-parse", "--show-toplevel"]);
Check(!inspectStart.Environment.ContainsKey("GIT_DIR") && !inspectStart.Environment.ContainsKey("GIT_INDEX_FILE")
    && !inspectStart.Environment.ContainsKey("GIT_CONFIG_PARAMETERS") && inspectStart.Environment["GIT_NO_LAZY_FETCH"] == "1"
    && inspectStart.Environment["GIT_OPTIONAL_LOCKS"] == "0", "Discovery ignores inherited repository and index overrides");
Check((await service.CreateTagAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("release/测试", "HEAD"))).Success, "Creates Unicode slash-separated tag at verified commit");
Check((await service.ListTagsAsync(id, user)).Single().Name == "release/测试", "Lists exact tag names");
Check(!(await service.CreateTagAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("release/测试"))).Success, "Duplicate tag cannot overwrite existing tag");
await Reject(async () => { await service.CreateTagAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("--force")); }, "Rejects tag option injection");
Check(!(await service.CreateTagAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("bad..tag"))).Success, "Rejects invalid ref syntax");
await Reject(async () => { await service.ListTagsAsync(id, Guid.NewGuid()); }, "Tag listing enforces repository owner");
await File.WriteAllTextAsync(Path.Combine(path, "file.txt"), "changed\n");
await File.WriteAllTextAsync(Path.Combine(path, "new 文件.txt"), "untracked\n");
Check(!(await service.CheckoutAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("file.txt"))).Success && await File.ReadAllTextAsync(Path.Combine(path, "file.txt")) == "changed\n", "Revision checkout rejects a file path instead of discarding its changes");
var patch = await service.ExportPatchAsync(id, user, new());
Check(patch.Patch.Contains("+changed") && patch.Patch.Contains("-base"), "Exports complete unstaged unified patch");
var patchPath = Path.Combine(root, "changes.patch"); await File.WriteAllTextAsync(patchPath, patch.Patch);
await Run(path, "checkout", "--", "file.txt");
Check((await service.ApplyPatchAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new(patchPath))).Success && await File.ReadAllTextAsync(Path.Combine(path, "file.txt")) == "changed\n", "Applies exported patch to the worktree");
Check(!(await service.ApplyPatchAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new(patchPath))).Success && await File.ReadAllTextAsync(Path.Combine(path, "file.txt")) == "changed\n", "A rejected patch preserves existing working files");

await File.WriteAllBytesAsync(Path.Combine(path, "file.txt"), [0, 1, 0]);
await Reject(async () => { await service.ExportPatchAsync(id, user, new()); }, "Binary patches cannot be exported as incomplete text");
await File.WriteAllTextAsync(Path.Combine(path, "file.txt"), new string('字', 100_000));
await Reject(async () => { await service.ExportPatchAsync(id, user, new()); }, "Patch size limit counts UTF-8 bytes rather than characters");
await File.WriteAllTextAsync(Path.Combine(path, "file.txt"), "changed\n");
await Run(path, "add", "file.txt");
Check(!(await service.ResetAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("file.txt", "mixed", await Run(path, "rev-parse", "HEAD"), "main"))).Success && (await service.ExportPatchAsync(id, user, new(Staged: true))).Patch.Contains("+changed"), "HEAD reset rejects file names instead of silently unstaging them");
Check((await service.ExportPatchAsync(id, user, new(Staged: true))).Patch.Contains("+changed"), "Exports index independently from worktree");
Check((await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("save", Message: "Unicode 测试"))).Success, "Stash saves tracked and untracked files");
var stash = (await service.ListStashesAsync(id, user)).Single();
Check(!File.Exists(Path.Combine(path, "new 文件.txt")) && await File.ReadAllTextAsync(Path.Combine(path, "file.txt")) == "base\n", "Stash cleans worktree without losing saved content");
Check(!(await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("drop", new string('0', 40)))).Success, "Stale stash selection cannot drop another entry");
Check((await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("apply", stash.Sha))).Success && (await service.ListStashesAsync(id, user)).Count == 1, "Apply restores content and keeps stash");
await Run(path, "reset", "--hard", "HEAD"); File.Delete(Path.Combine(path, "new 文件.txt"));
Check((await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("pop", stash.Sha))).Success && (await service.ListStashesAsync(id, user)).Count == 0, "Pop removes stash only after successful apply");
await Run(path, "reset", "--hard", "HEAD"); File.Delete(Path.Combine(path, "new 文件.txt"));
await File.WriteAllTextAsync(Path.Combine(path, "file.txt"), "stashed\n");
await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("save")); stash = (await service.ListStashesAsync(id, user)).Single();
await File.WriteAllTextAsync(Path.Combine(path, "file.txt"), "committed\n"); await Run(path, "commit", "-am", "advance");
var pop = await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("pop", stash.Sha));
Check(!pop.Success && pop.Conflicts?.Contains("file.txt") == true && (await service.ListStashesAsync(id, user)).Count == 1, "Conflicted pop retains stash and reports exact conflict");
await Run(path, "reset", "--hard", "HEAD");
Check((await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("drop", stash.Sha))).Success, "Explicit stash drop removes selected SHA");
var linked = Path.Combine(root, "linked 文件");
Check((await service.CreateWorktreeAsync(id, user, new((await service.GetStatusAsync(id, user)).WorkspaceRevision, linked, "HEAD", "feature/linked"))).Success, "Creates linked worktree with a new branch");
Check((await service.ListWorktreesAsync(id, user)).Any(tree => tree.Path.Replace('\\', '/') == linked.Replace('\\', '/') && tree.Branch == "feature/linked"), "Lists linked path and branch with spaces and Unicode");
var removal = (await service.ListWorktreesAsync(id, user)).Single(tree => tree.Path == linked).RemovalRevision;
Check(removal != null, "Clean linked worktree supplies a removal revision");
await File.WriteAllTextAsync(Path.Combine(linked, "file.txt"), "dirty\n");
Check(!(await service.RemoveWorktreeAsync(id, user, new(removal, linked))).Success && Directory.Exists(linked), "Dirty worktree removal is refused without deleting files");
await Run(linked, "reset", "--hard", "HEAD");
await Run(path, "worktree", "lock", linked);
Check(!(await service.RemoveWorktreeAsync(id, user, new(removal, linked))).Success, "Locked worktree removal is refused");
await Run(path, "worktree", "unlock", linked);
await File.AppendAllTextAsync(Path.Combine(path, ".git", "info", "exclude"), "\nignored-local.tmp\n");
var ignored = Path.Combine(linked, "ignored-local.tmp");
await File.WriteAllTextAsync(ignored, "preserve");
Check(!(await service.RemoveWorktreeAsync(id, user, new(removal, linked))).Success
    && await File.ReadAllTextAsync(ignored) == "preserve", "Ignored worktree data blocks removal");
File.Delete(ignored);
await Run(linked, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "--allow-empty", "-m", "other window");
Check(!(await service.RemoveWorktreeAsync(id, user, new(removal, linked))).Success && Directory.Exists(linked),
    "A new linked HEAD invalidates removal");
removal = (await service.ListWorktreesAsync(id, user)).Single(tree => tree.Path == linked).RemovalRevision;
Check((await service.RemoveWorktreeAsync(id, user, new(removal, linked))).Success && !Directory.Exists(linked), "Clean linked worktree can be removed");
Check(!(await service.RemoveWorktreeAsync(id, user, new(removal, path))).Success, "Main worktree cannot be removed");
await Reject(async () => { await service.CreateWorktreeAsync(id, user, new((await service.GetStatusAsync(id, user)).WorkspaceRevision, "relative")); }, "Relative worktree destinations are rejected");
await Reject(async () => { await service.CreateWorktreeAsync(id, user, new((await service.GetStatusAsync(id, user)).WorkspaceRevision, Path.Combine(path, ".git", "bad"))); }, "Destinations inside .git are rejected");
await Reject(async () => { await service.CreateWorktreeAsync(id, user, new((await service.GetStatusAsync(id, user)).WorkspaceRevision, Path.Combine(path, ".GIT", "bad"))); }, "Git metadata path protection is case-insensitive");
var clonePath = Path.Combine(root, "clone");
var clone = await service.CloneAsync(new(path, clonePath), user);
if (!clone.Result.Success)
    throw new InvalidOperationException($"Local Git clone failed: {clone.Result.Message}");
Check(Directory.Exists(Path.Combine(clonePath, ".git")) && clone.DestinationPath == clonePath,
    "Clone returns the native destination without registering it");
await Reject(async () => { await service.CloneAsync(new("ext::anything", Path.Combine(root, "unsafe")), user); }, "Clone rejects external command transports");
Check(!(await service.CloneAsync(new(path, clonePath), user)).Result.Success, "Clone refuses a nonempty destination");
var (integrate, integrateId) = await Setup("integrate");
await Run(integrate, "checkout", "-b", "topic"); await File.WriteAllTextAsync(Path.Combine(integrate, "topic.txt"), "topic\n"); await Run(integrate, "add", "."); await Run(integrate, "commit", "-m", "topic");
var topic = await Run(integrate, "rev-parse", "HEAD");
await Run(integrate, "checkout", "main"); await File.WriteAllTextAsync(Path.Combine(integrate, "main.txt"), "main\n"); await Run(integrate, "add", "."); await Run(integrate, "commit", "-m", "main");
Check((await service.RebaseAsync(integrateId, (await service.GetStatusAsync(integrateId, user)).WorkspaceRevision!, user, new("topic"))).Success && File.Exists(Path.Combine(integrate, "topic.txt")), "Rebase actually reapplies current commits onto selected branch");
await Run(integrate, "checkout", "-b", "pick", "main~1");
await File.WriteAllTextAsync(Path.Combine(integrate, "pick.txt"), "picked\n"); await Run(integrate, "add", "."); await Run(integrate, "commit", "-m", "pick");
var pick = await Run(integrate, "rev-parse", "HEAD"); await Run(integrate, "checkout", "main");
Check((await service.CherryPickAsync(integrateId, (await service.GetStatusAsync(integrateId, user)).WorkspaceRevision!, user, new(pick))).Success && File.Exists(Path.Combine(integrate, "pick.txt")), "Cherry-pick creates a real commit and worktree change");
Check((await service.ExportPatchAsync(integrateId, user, new(pick))).Patch.Contains("+picked"), "Exports selected commit patch");
await Reject(async () => { await service.RebaseAsync(integrateId, (await service.GetStatusAsync(integrateId, user)).WorkspaceRevision!, user, new("--exec=bad")); }, "Rejects rebase option injection");
await Reject(async () => { await service.RebaseAsync(integrateId, (await service.GetStatusAsync(integrateId, user)).WorkspaceRevision!, Guid.NewGuid(), new("main")); }, "Rebase enforces repository owner");
var (conflictPath, conflictId) = await Setup("rebase-conflict");
await Run(conflictPath, "checkout", "-b", "topic"); await File.WriteAllTextAsync(Path.Combine(conflictPath, "file.txt"), "theirs\n"); await Run(conflictPath, "commit", "-am", "theirs");
await Run(conflictPath, "checkout", "main"); await File.WriteAllTextAsync(Path.Combine(conflictPath, "file.txt"), "ours\n"); await Run(conflictPath, "commit", "-am", "ours");
var rebased = await service.RebaseAsync(conflictId, (await service.GetStatusAsync(conflictId, user)).WorkspaceRevision!, user, new("topic"));
Check(!rebased.Success && rebased.Conflicts?.Single() == "file.txt" && (await service.GetConflictStateAsync(conflictId, user)).Operation == "rebase", "Rebase conflict feeds the existing resolver lifecycle");
Check(!(await service.CherryPickAsync(conflictId, (await service.GetStatusAsync(conflictId, user)).WorkspaceRevision!, user, new("topic"))).Success, "New integration cannot overwrite an in-progress operation");
Check((await service.ConflictOperationAsync(conflictId, user, new("rebase", "abort"))).Success && await File.ReadAllTextAsync(Path.Combine(conflictPath, "file.txt")) == "ours\n", "Abort restores pre-rebase worktree");
Check(!(await service.ResetAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("HEAD", "hard", await Run(path, "rev-parse", "HEAD"), "main"))).Success, "UI reset contract never permits hard reset");
foreach (var command in new[] { "stash", "tag", "worktree", "apply", "check-ref-format" }) Check(UserExecutionGitPolicy.IsAllowed([command, "--help"]), "Shared Helper allowlist supports " + command);
Check(UserExecutionGitPolicy.IsAllowed(["clone", "--", "https://example.invalid/repo", "/tmp/repo"]) && !UserExecutionGitPolicy.IsAllowed(["clone", "-u", "evil", "url", "path"]) && !UserExecutionGitPolicy.IsAllowed(["apply", "--unsafe-paths"]) && !UserExecutionGitPolicy.IsAllowed(["clone", "--upload-pack=evil", "url", "path"]) && !UserExecutionGitPolicy.IsAllowed(["clone", "ext::evil", "path"]), "Shared execution policy rejects arbitrary transport commands");
// One askpass implementation now serves both the Server's in-process runner and the privileged
// Helper, so the credential never reaches a command line on either path.
var askPass = GitAskPassScope.Create("octocat", "token-value") ?? throw new Exception("AskPass scope was not created");
var askPassInfo = new ProcessStartInfo("git");
askPass.ApplyTo(askPassInfo);
Check(askPassInfo.Environment["GIT_ASKPASS"] == askPass.Path
    && askPassInfo.Environment["GIT_ASKPASS_REQUIRE"] == "force"
    && askPassInfo.Environment["RELAXKONOS_GIT_ASKPASS_USERNAME"] == "octocat"
    && File.ReadAllText(askPass.Path).Contains("RELAXKONOS_GIT_ASKPASS_PASSWORD", StringComparison.Ordinal)
    && !File.ReadAllText(askPass.Path).Contains("token-value", StringComparison.Ordinal),
    "AskPass scope points one child process at a script that reads the secret from its environment");
var askPassPath = askPass.Path;
// Exercise Git's real askpass launch, including a URL prompt containing shell metacharacters.
// Disable host helpers/configuration so this test never reads or writes a real credential store.
foreach (var (username, password) in new[] { ("octocat", "token-value"), ("测试 & user", "令牌 &|<>^%!\"'() token") })
{
    using var scope = GitAskPassScope.Create(username, password)!;
    using var credential = new Process { StartInfo = new(git) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardOutputEncoding = System.Text.Encoding.UTF8 } };
    string[] credentialArgs = ["-c", "credential.helper=", "credential", "fill"];
    UserExecutionGitPolicy.ApplySafeEnvironment(credential.StartInfo, credentialArgs);
    scope.ApplyTo(credential.StartInfo);
    credential.StartInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
    credential.StartInfo.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
    foreach (var argument in credentialArgs) credential.StartInfo.ArgumentList.Add(argument);
    credential.Start();
    var outputTask = credential.StandardOutput.ReadToEndAsync();
    var errorTask = credential.StandardError.ReadToEndAsync();
    await credential.StandardInput.WriteAsync("protocol=https\nhost=example.invalid\npath=repo?a&b\n\n");
    credential.StandardInput.Close();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    try { await credential.WaitForExitAsync(timeout.Token); }
    catch { credential.Kill(entireProcessTree: true); throw; }
    var output = (await outputTask).Replace("\r\n", "\n");
    _ = await errorTask;
    Check(credential.ExitCode == 0 && output.Split('\n').Contains("username=" + username) && output.Split('\n').Contains("password=" + password),
        "Real Git reads exact askpass credentials, including Unicode and shell metacharacters");
}
askPass.Dispose();
Check(!File.Exists(askPassPath) && GitAskPassScope.Create(null, "token") is null && GitAskPassScope.Create("user", "") is null,
    "AskPass scope deletes its script and refuses an incomplete credential");
var (graphPath, graphId) = await Setup("graph");
await Run(graphPath, "checkout", "-b", "feature/ui");
await File.WriteAllTextAsync(Path.Combine(graphPath, "feature.txt"), "feature\n"); await Run(graphPath, "add", "."); await Run(graphPath, "commit", "-m", "feature");
var featureSha = await Run(graphPath, "rev-parse", "HEAD");
await Run(graphPath, "checkout", "main"); await File.WriteAllTextAsync(Path.Combine(graphPath, "main.txt"), "main\n"); await Run(graphPath, "add", "."); await Run(graphPath, "commit", "-m", "main");
var mainSha = await Run(graphPath, "rev-parse", "HEAD");
await Run(graphPath, "merge", "--no-ff", "feature/ui", "-m", "merge");
var mergeSha = await Run(graphPath, "rev-parse", "HEAD");
var graph = await service.GetGraphAsync(graphId, user);
Check(graph.Single(item => item.Sha == mergeSha).Parents.SequenceEqual(new[] { mainSha, featureSha }), "Graph API preserves both real merge parents in Git order");
var featureGraph = await service.GetGraphAsync(graphId, user, "feature/ui");
Check(featureGraph.Any(item => item.Sha == featureSha) && featureGraph.All(item => item.Sha != mainSha && item.Sha != mergeSha), "Each graph can be scoped to its own branch reference");
await Run(graphPath, "checkout", "--detach", featureSha);
Check((await service.GetGraphAsync(graphId, user)).Single(item => item.IsHead).Sha == featureSha, "Graph marks the actual detached HEAD independently from branch labels");
await Run(graphPath, "checkout", "main");
await Run(graphPath, "tag", "-a", "annotated", "-m", "annotation");
Check((await service.ListTagsAsync(graphId, user)).Single().Sha == mergeSha, "Annotated tags are peeled to the commit used by graph labels");
await Run(graphPath, "checkout", "--orphan", "independent"); await Run(graphPath, "commit", "--allow-empty", "-m", "independent");
var independentSha = await Run(graphPath, "rev-parse", "HEAD"); await Run(graphPath, "checkout", "main");
Check((await service.GetLogAsync(graphId, user)).Any(item => item.Sha == independentSha) && (await service.GetLogAsync(graphId, user, query: new(Reference: "main"))).All(item => item.Sha != independentSha), "All-branch log includes an unmerged root while a branch-filtered log excludes it");
await Reject(async () => { await service.GetGraphAsync(graphId, Guid.NewGuid()); }, "Graph data enforces repository ownership");
await Reject(async () => { await service.GetGraphAsync(graphId, user, "--all"); }, "Graph reference cannot inject command options");
await service.CreateTagAsync(graphId, (await service.GetStatusAsync(graphId, user)).WorkspaceRevision!, user, new("console-trace"));
await service.CreateTagAsync(graphId, (await service.GetStatusAsync(graphId, user)).WorkspaceRevision!, user, new("console-trace"));
var transcript = await service.GetConsoleAsync(graphId, user);
Check(transcript.Any(item => item.Command.Contains("tag -- console-trace") && item.ExitCode == 0) && transcript.Any(item => item.ExitCode != 0 && item.Error.Length > 0), "Console contains actual successful and failed Git commands, exit codes and stderr");
Check(transcript.All(item => !item.Command.Contains("stash")) && (await service.GetConsoleAsync(graphId, user, transcript.Max(item => item.Sequence))).Count == 0, "Console is repository-scoped and supports an incremental cursor");
await Reject(async () => { await service.GetConsoleAsync(graphId, Guid.NewGuid()); }, "Console data cannot cross user boundaries");
await service.StashAsync(id, (await service.GetStatusAsync(id, user)).WorkspaceRevision!, user, new("save", Message: "https://name:trace-secret@example.invalid/repo?token=private-token"));
var safe = await service.GetConsoleAsync(id, user);
Check(safe.Any(item => item.Command.Contains("https://example.invalid/repo")) && safe.All(item => !(item.Command + item.Output + item.Error).Contains("trace-secret") && !(item.Command + item.Output + item.Error).Contains("private-token")), "Console removes URL passwords and query tokens from real command records");
Check((await service.GetConsoleAsync(await GitRegistrationChecks.BindAsync(service, clonePath, user), user)).Any(item => item.Command.StartsWith("git clone --")), "Successful clone transcript follows the native destination");
http.HttpContext.Features.Set(new GitConsoleScope(Guid.NewGuid().ToString()));
Check((await service.GetConsoleAsync(graphId, user)).Count == 0, "Console isolates different observation scopes for the same account");
http.HttpContext.Features.Set(consoleScope);
Directory.Move(Path.Combine(graphPath, ".git"), graphPath + "-old-admin");
await Run(graphPath, "init");
var replacement = await GitRegistrationChecks.BindAsync(service, graphPath, user);
Check((await service.GetConsoleAsync(replacement, user)).Count == 0 && (await service.GetConsoleAsync(graphId, user)).Count == 0,
    "Console rejects prior history after same-root admin replacement, including a stale target");
await GitRegistrationChecks.RunAsync(root);
Console.WriteLine($"Git workspace integration checks passed: {count}. Temporary repositories: {root}");

sealed class Factory(DbContextOptions<RelaxKonOsDbContext> options) : IDbContextFactory<RelaxKonOsDbContext>
{ public RelaxKonOsDbContext CreateDbContext() => new(options); }
sealed class UserMode : IServerModeResolver
{
    public ServerMode Mode => ServerMode.User;
    public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
    public bool Supports(ServerHostFeature feature) => false;
}
public class RejectProxy : DispatchProxy
{ protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new Exception("User-mode tests must not use Helper: " + method?.Name); }
