internal static partial class ServerCoreChecks
{
internal static void VerifyLinuxUserFileOperationCommit(string root)
{
    if (!OperatingSystem.IsLinux()) return;
    var operationRoot = Path.Combine(root, "linux-user-file-operations");
    Directory.CreateDirectory(operationRoot);

    var sourceFile = Path.Combine(operationRoot, "source.txt");
    var targetFile = Path.Combine(operationRoot, "target.txt");
    File.WriteAllText(sourceFile, "new");
    File.WriteAllText(targetFile, "old");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Copy(sourceFile, targetFile, overwrite: true);
    TestAssert.Assert(File.ReadAllText(targetFile) == "new" && File.Exists(sourceFile),
        "Linux user file copy did not atomically replace the destination while retaining its source.");

    var sourceDirectory = Path.Combine(operationRoot, "source-directory");
    var targetDirectory = Path.Combine(operationRoot, "target-directory");
    Directory.CreateDirectory(sourceDirectory);
    Directory.CreateDirectory(targetDirectory);
    File.WriteAllText(Path.Combine(sourceDirectory, "new.txt"), "new");
    File.WriteAllText(Path.Combine(targetDirectory, "old.txt"), "old");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Move(sourceDirectory, targetDirectory, overwrite: true);
    TestAssert.Assert(!Directory.Exists(sourceDirectory)
        && File.ReadAllText(Path.Combine(targetDirectory, "new.txt")) == "new"
        && !File.Exists(Path.Combine(targetDirectory, "old.txt")),
        "Linux user directory move did not replace the destination only after staging completed.");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Move(targetDirectory, targetDirectory, overwrite: true);
    TestAssert.Assert(File.Exists(Path.Combine(targetDirectory, "new.txt")),
        "A same-path Linux user move removed its own destination.");
    var descendantRejected = false;
    try
    {
        RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Copy(targetDirectory,
            Path.Combine(targetDirectory, "nested-copy"), overwrite: false);
    }
    catch (ArgumentException) { descendantRejected = true; }
    TestAssert.Assert(descendantRejected, "Linux user directory copy accepted its own descendant as the destination.");

    var externalDirectory = Path.Combine(operationRoot, "external-directory");
    var linkedSource = Path.Combine(operationRoot, "linked-source");
    var linkedTarget = Path.Combine(operationRoot, "linked-target");
    Directory.CreateDirectory(externalDirectory);
    Directory.CreateDirectory(linkedSource);
    File.WriteAllText(Path.Combine(externalDirectory, "outside.txt"), "outside");
    Directory.CreateSymbolicLink(Path.Combine(linkedSource, "external-link"), externalDirectory);
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Copy(linkedSource, linkedTarget, overwrite: false);
    var copiedLink = new DirectoryInfo(Path.Combine(linkedTarget, "external-link"));
    TestAssert.Assert(copiedLink.LinkTarget == externalDirectory
        && copiedLink.Attributes.HasFlag(FileAttributes.ReparsePoint),
        "Linux user directory copy traversed a symbolic link instead of copying the link itself.");
    TestAssert.Assert(!Directory.EnumerateFileSystemEntries(operationRoot, ".relaxkonos-*", SearchOption.TopDirectoryOnly).Any(),
        "Linux user file operations left a staging or backup artifact after a successful commit.");

    var renameSource = Path.Combine(operationRoot, "rename-source.txt");
    var renameTarget = Path.Combine(operationRoot, "rename-target.txt");
    File.WriteAllText(renameSource, "rename");
    TestAssert.Assert(!RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Rename(renameSource,
            Path.GetFileName(renameTarget))
        && !File.Exists(renameSource) && File.ReadAllText(renameTarget) == "rename",
        "Linux user file rename did not operate relative to its opened parent directory.");
    var overwriteRenameRejected = false;
    File.WriteAllText(renameSource, "replacement");
    try
    {
        RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Rename(renameSource,
            Path.GetFileName(renameTarget));
    }
    catch (IOException) { overwriteRenameRejected = true; }
    TestAssert.Assert(overwriteRenameRejected && File.ReadAllText(renameTarget) == "rename",
        "Linux user file rename replaced an existing destination.");

    var deleteExternal = Path.Combine(operationRoot, "delete-external");
    var deleteTree = Path.Combine(operationRoot, "delete-tree");
    Directory.CreateDirectory(deleteExternal);
    Directory.CreateDirectory(deleteTree);
    File.WriteAllText(Path.Combine(deleteExternal, "keep.txt"), "keep");
    Directory.CreateSymbolicLink(Path.Combine(deleteTree, "external-link"), deleteExternal);
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Delete(deleteTree);
    TestAssert.Assert(!Directory.Exists(deleteTree)
        && File.ReadAllText(Path.Combine(deleteExternal, "keep.txt")) == "keep",
        "Descriptor-relative recursive delete followed a symbolic link outside its tree.");

    var readParent = Path.Combine(operationRoot, "read-parent");
    var movedReadParent = Path.Combine(operationRoot, "read-parent-moved");
    var readPath = Path.Combine(readParent, "value.txt");
    Directory.CreateDirectory(readParent);
    File.WriteAllText(readPath, "original-read");
    using (var openedRead = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.OpenRead(readPath))
    {
        Directory.Move(readParent, movedReadParent);
        Directory.CreateDirectory(readParent);
        File.WriteAllText(readPath, "replacement-read");
        using var reader = new StreamReader(openedRead, Encoding.UTF8);
        TestAssert.Assert(reader.ReadToEnd() == "original-read",
            "An opened user-execution read followed a replaced lexical parent path.");
    }

    var createdRoot = Path.Combine(operationRoot, "descriptor-created");
    var createdTarget = Path.Combine(createdRoot, "one", "two", "three");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateDirectory(createdTarget);
    TestAssert.Assert(Directory.Exists(createdTarget),
        "Descriptor-relative recursive directory creation did not create the requested tree.");

    // Privileged file roots are capability boundaries. Once their root descriptor is pinned, a
    // caller must not be able to swap an as-yet-unopened child directory for a symlink and steer
    // a root-owned write outside the approved tree.
    var privilegedRoot = Path.Combine(operationRoot, "privileged-root");
    var privilegedChild = Path.Combine(privilegedRoot, "child");
    var outsidePrivilegedRoot = Path.Combine(operationRoot, "outside-privileged-root");
    Directory.CreateDirectory(privilegedChild);
    Directory.CreateDirectory(outsidePrivilegedRoot);
    using (RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.AnchorAllowedRoots([privilegedRoot]))
    {
        RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WriteAllBytes(
            Path.Combine(privilegedChild, "inside.txt"), Encoding.UTF8.GetBytes("inside"));
        var outsideFile = Path.Combine(outsidePrivilegedRoot, "outside-source.txt");
        var leafLink = Path.Combine(privilegedChild, "outside-link.txt");
        File.WriteAllText(outsideFile, "outside-source");
        File.CreateSymbolicLink(leafLink, outsideFile);
        var leafReadRejected = false;
        try { using var _ = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.OpenRead(leafLink); }
        catch (UnauthorizedAccessException) { leafReadRejected = true; }
        TestAssert.Assert(leafReadRejected,
            "A leaf symlink inside a privileged root was followed for a root-owned read.");
        Directory.Delete(privilegedChild, recursive: true);
        Directory.CreateSymbolicLink(privilegedChild, outsidePrivilegedRoot);
        var escapedWriteRejected = false;
        try
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WriteAllBytes(
                Path.Combine(privilegedChild, "outside.txt"), Encoding.UTF8.GetBytes("outside"));
        }
        catch (UnauthorizedAccessException) { escapedWriteRejected = true; }
        TestAssert.Assert(escapedWriteRejected && !File.Exists(Path.Combine(outsidePrivilegedRoot, "outside.txt")),
            "A replaced privileged-root child redirected a descriptor-relative write outside its policy.");
    }

    // The Server routes an administrator to the privileged file path only for a structured
    // AccessDenied result.  Verify that openat's EACCES result is not downgraded to Conflict
    // while descending an existing directory. Root intentionally bypasses this POSIX check, so
    // a root-run test process cannot exercise this kernel refusal.
    if (GetEffectiveUserId() != 0)
    {
        var deniedParent = Path.Combine(operationRoot, "permission-denied-parent");
        Directory.CreateDirectory(deniedParent);
        File.SetUnixFileMode(deniedParent, UnixFileMode.None);
        try
        {
            var accessDenied = false;
            try { RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateDirectory(Path.Combine(deniedParent, "child")); }
            catch (UnauthorizedAccessException) { accessDenied = true; }
            TestAssert.Assert(accessDenied,
                "A native EACCES while opening a directory was not surfaced as AccessDenied.");
        }
        finally
        {
            File.SetUnixFileMode(deniedParent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    var createLinkTarget = Path.Combine(operationRoot, "create-link-target");
    var createLink = Path.Combine(operationRoot, "create-link");
    Directory.CreateDirectory(createLinkTarget);
    Directory.CreateSymbolicLink(createLink, createLinkTarget);
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateDirectory(
        Path.Combine(createLink, "nested"));
    TestAssert.Assert(Directory.Exists(Path.Combine(createLinkTarget, "nested")),
        "Descriptor-relative directory creation did not preserve existing symlink semantics.");

    var modeTarget = Path.Combine(operationRoot, "mode-target.txt");
    var modeTree = Path.Combine(operationRoot, "mode-tree");
    var modeChild = Path.Combine(modeTree, "child");
    Directory.CreateDirectory(modeChild);
    var modeLeaf = Path.Combine(modeChild, "leaf.txt");
    File.WriteAllText(modeLeaf, "leaf");
    var externalModeFile = Path.Combine(operationRoot, "external-mode.txt");
    File.WriteAllText(externalModeFile, "external");
    File.SetUnixFileMode(externalModeFile, UnixFileMode.UserRead);
    File.CreateSymbolicLink(Path.Combine(modeChild, "external-link"), externalModeFile);
    Directory.CreateSymbolicLink(Path.Combine(modeChild, "cycle"), modeTree);
    var beforeLeaf = File.GetUnixFileMode(modeLeaf);
    var treeMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.SetUnixFileMode(modeTree, treeMode, false);
    TestAssert.Assert(File.GetUnixFileMode(modeLeaf) == beforeLeaf,
        "Nonrecursive permission changes must leave descendants unchanged.");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.SetUnixFileMode(modeTree, treeMode, true);
    TestAssert.Assert(File.GetUnixFileMode(modeTree) == treeMode
        && File.GetUnixFileMode(modeChild) == treeMode && File.GetUnixFileMode(modeLeaf) == treeMode
        && File.GetUnixFileMode(externalModeFile) == UnixFileMode.UserRead,
        "Recursive permission changes must update all descendants and skip links and cycles.");
    var modeLink = Path.Combine(operationRoot, "mode-link.txt");
    File.WriteAllText(modeTarget, "mode");
    File.CreateSymbolicLink(modeLink, modeTarget);
    File.SetUnixFileMode(modeTarget, UnixFileMode.None);
    var modeMetadata = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.SetUnixFileMode(modeLink,
        UnixFileMode.UserRead | UnixFileMode.UserWrite, false);
    TestAssert.Assert(File.GetUnixFileMode(modeTarget)
            == (UnixFileMode.UserRead | UnixFileMode.UserWrite)
        && modeMetadata.Attributes.HasFlag(FileAttributes.ReparsePoint)
        && modeMetadata.UnixMode == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
        "Descriptor-anchored POSIX mode update did not bind and report the symlink target correctly.");
    var targetMetadata = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(modeLink);
    TestAssert.Assert(targetMetadata is { IsDirectory: false }
        && targetMetadata.Attributes.HasFlag(FileAttributes.ReparsePoint)
        && targetMetadata.Size == 4,
        "Descriptor-relative metadata did not preserve the user-visible symlink target semantics.");

    var atomicWrite = Path.Combine(operationRoot, "atomic-write.txt");
    File.WriteAllText(atomicWrite, "old-content");
    File.SetUnixFileMode(atomicWrite, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WriteAllBytes(atomicWrite, Encoding.UTF8.GetBytes("new-content"));
    TestAssert.Assert(File.ReadAllText(atomicWrite) == "new-content"
        && File.GetUnixFileMode(atomicWrite) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
        "Linux user file write did not atomically replace content while preserving the existing mode.");

    // Simulate a Helper killed after moving the old destination into its transaction directory.
    // A later directory listing/new operation must restore the old destination before discarding
    // the incomplete staged replacement.
    var interruptedDestination = Path.Combine(operationRoot, "interrupted-write.txt");
    var interruptedTransaction = TransactionRoot(operationRoot, int.MaxValue, 1);
    Directory.CreateDirectory(interruptedTransaction);
    File.WriteAllText(Path.Combine(interruptedTransaction, "backup"), "old");
    File.WriteAllText(Path.Combine(interruptedTransaction, "staged"), "partial-new");
    WriteTransactionManifest(interruptedTransaction, interruptedDestination, int.MaxValue, 1);
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
    TestAssert.Assert(File.ReadAllText(interruptedDestination) == "old" && !Directory.Exists(interruptedTransaction),
        "Abandoned Linux user file transaction did not restore its pre-commit destination.");

    // If the final destination is already present, the rename committed before termination and
    // recovery must keep it while removing only the obsolete backup.
    var committedDestination = Path.Combine(operationRoot, "committed-write.txt");
    var committedTransaction = TransactionRoot(operationRoot, int.MaxValue, 1);
    File.WriteAllText(committedDestination, "new");
    Directory.CreateDirectory(committedTransaction);
    File.WriteAllText(Path.Combine(committedTransaction, "backup"), "old");
    WriteTransactionManifest(committedTransaction, committedDestination, int.MaxValue, 1);
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
    TestAssert.Assert(File.ReadAllText(committedDestination) == "new" && !Directory.Exists(committedTransaction),
        "Abandoned Linux user file transaction rolled back an already committed destination.");

    // A delete commits when the source is atomically moved into the transaction directory. If
    // cleanup is interrupted, the source must remain absent and recovery must finish deleting
    // the hidden staged tree rather than exposing a partially deleted directory at its old path.
    var deletedDestination = Path.Combine(operationRoot, "deleted-tree");
    var interruptedDelete = TransactionRoot(operationRoot, int.MaxValue, 1);
    Directory.CreateDirectory(Path.Combine(interruptedDelete, "staged"));
    File.WriteAllText(Path.Combine(interruptedDelete, "staged", "partially-removed.txt"), "remaining");
    WriteTransactionManifest(interruptedDelete, deletedDestination, int.MaxValue, 1);
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
    TestAssert.Assert(!Directory.Exists(deletedDestination) && !Directory.Exists(interruptedDelete),
        "Abandoned Linux delete transaction did not complete its hidden cleanup.");

    var recoveryParent = Path.Combine(operationRoot, "recovery-parent");
    var movedRecoveryParent = Path.Combine(operationRoot, "recovery-parent-moved");
    Directory.CreateDirectory(recoveryParent);
    var recoveryDestination = Path.Combine(recoveryParent, "recovered.txt");
    var movedRecoveryDestination = Path.Combine(movedRecoveryParent, "recovered.txt");
    var anchoredRecoveryTransaction = TransactionRoot(recoveryParent, int.MaxValue, 1);
    Directory.CreateDirectory(anchoredRecoveryTransaction);
    File.WriteAllText(Path.Combine(anchoredRecoveryTransaction, "backup"), "anchored-old");
    WriteTransactionManifest(anchoredRecoveryTransaction, recoveryDestination, int.MaxValue, 1);
    Directory.Move(recoveryParent, movedRecoveryParent);
    Directory.CreateDirectory(recoveryParent);
    File.WriteAllText(Path.Combine(recoveryParent, "replacement.txt"), "replacement");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(movedRecoveryParent);
    TestAssert.Assert(File.ReadAllText(movedRecoveryDestination) == "anchored-old"
        && File.ReadAllText(Path.Combine(recoveryParent, "replacement.txt")) == "replacement"
        && !Directory.Exists(Path.Combine(movedRecoveryParent,
            Path.GetFileName(anchoredRecoveryTransaction))),
        "Transaction recovery did not remain valid and anchored after its parent directory was renamed.");

    var legacyTransaction = TransactionRoot(operationRoot, int.MaxValue, 1);
    Directory.CreateDirectory(legacyTransaction);
    File.WriteAllText(Path.Combine(legacyTransaction, "staged"), "keep-unrecognized");
    File.WriteAllText(Path.Combine(legacyTransaction, "manifest"), string.Join('\n',
        "1", int.MaxValue.ToString(), "1",
        Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.Combine(operationRoot, "legacy.txt"))),
        string.Empty));
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
    TestAssert.Assert(File.ReadAllText(Path.Combine(legacyTransaction, "staged")) == "keep-unrecognized",
        "User-execution recovery accepted or deleted a legacy transaction format.");
    Directory.Delete(legacyTransaction, recursive: true);

    // Recovery must not race a second live one-shot Helper operating in the same directory.
    var liveDestination = Path.Combine(operationRoot, "live-write.txt");
    using (var current = System.Diagnostics.Process.GetCurrentProcess())
    {
        var liveTransaction = TransactionRoot(operationRoot, current.Id,
            current.StartTime.ToUniversalTime().Ticks);
        Directory.CreateDirectory(liveTransaction);
        WriteTransactionManifest(liveTransaction, liveDestination, current.Id,
            current.StartTime.ToUniversalTime().Ticks);
        RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
        TestAssert.Assert(Directory.Exists(liveTransaction),
            "Linux user file recovery removed a live concurrent transaction.");
        Directory.Delete(liveTransaction, recursive: true);
    }

    var incompleteTransaction = Path.Combine(operationRoot,
        $".relaxkonos-stage-v1-{int.MaxValue}-1-{Guid.NewGuid():N}.tmp");
    Directory.CreateDirectory(incompleteTransaction);
    File.WriteAllText(Path.Combine(incompleteTransaction, "manifest.pending"), "partial");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
    TestAssert.Assert(!Directory.Exists(incompleteTransaction),
        "Linux user file recovery left a verifiably abandoned manifest initialization behind.");

    var unrelatedHiddenDirectory = Path.Combine(operationRoot, ".relaxkonos-stage-v1-untrusted.tmp");
    Directory.CreateDirectory(unrelatedHiddenDirectory);
    File.WriteAllText(Path.Combine(unrelatedHiddenDirectory, "user-data.txt"), "keep");
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
    TestAssert.Assert(File.ReadAllText(Path.Combine(unrelatedHiddenDirectory, "user-data.txt")) == "keep",
        "Linux user file recovery removed an unverified lookalike directory.");
    Directory.Delete(unrelatedHiddenDirectory, recursive: true);

    // Exercise an actual forced process termination. The FIFO makes the child block only after
    // its durable manifest and staging directory exist, so the parent can deterministically kill
    // it at the same boundary used by a timed-out one-shot Helper.
    var killedSource = Path.Combine(operationRoot, "killed-source");
    var killedDestination = Path.Combine(operationRoot, "killed-destination");
    Directory.CreateDirectory(killedSource);
    Directory.CreateDirectory(killedDestination);
    File.WriteAllText(Path.Combine(killedDestination, "old.txt"), "old");
    var fifo = Path.Combine(killedSource, "blocked-input");
    if (MkFifo(fifo, Convert.ToUInt32("600", 8)) != 0)
        throw new IOException($"Could not create the user-execution test FIFO (errno {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}).");
    using (var child = StartCopyWorker(killedSource, killedDestination))
    {
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            string? transaction = null;
            while (DateTime.UtcNow < deadline && !child.HasExited)
            {
                transaction = Directory.EnumerateDirectories(operationRoot, ".relaxkonos-stage-v1-*.tmp",
                    SearchOption.TopDirectoryOnly).FirstOrDefault(path => Directory.Exists(Path.Combine(path, "staged")));
                if (transaction is not null) break;
                Thread.Sleep(5);
            }
            TestAssert.Assert(transaction is not null && !child.HasExited,
                "The forced-termination worker did not reach its staged copy boundary.");
            TestAssert.Assert(File.GetUnixFileMode(transaction!)
                == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute),
                "The user-execution transaction directory was not restricted to its target OS user.");
            child.Kill(entireProcessTree: true);
            child.WaitForExit();
            TestAssert.Assert(Directory.Exists(transaction!),
                "The forced-termination worker unexpectedly removed its interrupted transaction.");
        }
        finally
        {
            TerminateWorker(child, resume: false);
        }
    }
    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.RecoverAbandonedInDirectory(operationRoot);
    TestAssert.Assert(File.ReadAllText(Path.Combine(killedDestination, "old.txt")) == "old"
        && !Directory.EnumerateDirectories(operationRoot, ".relaxkonos-stage-v1-*.tmp",
            SearchOption.TopDirectoryOnly).Any(),
        "A real forced process termination was not recovered without changing the old destination.");

    // Verify the commit remains attached to the parent directory opened at transaction start.
    // Replacing the lexical parent path while the copy is blocked must not redirect the rename.
    var anchoredSource = Path.Combine(operationRoot, "anchored-source");
    var anchoredParent = Path.Combine(operationRoot, "anchored-parent");
    var movedAnchoredParent = Path.Combine(operationRoot, "anchored-parent-moved");
    var anchoredDestination = Path.Combine(anchoredParent, "destination");
    Directory.CreateDirectory(anchoredSource);
    Directory.CreateDirectory(anchoredDestination);
    File.WriteAllText(Path.Combine(anchoredDestination, "old.txt"), "old");
    for (var index = 0; index < 2_000; index++)
        File.WriteAllText(Path.Combine(anchoredSource, $"payload-{index:D4}.txt"), index.ToString());
    using (var child = StartCopyWorker(anchoredSource, anchoredDestination))
    {
        var stopped = false;
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            string? transaction = null;
            while (DateTime.UtcNow < deadline && !child.HasExited)
            {
                transaction = Directory.EnumerateDirectories(anchoredParent, ".relaxkonos-stage-v1-*.tmp",
                    SearchOption.TopDirectoryOnly).FirstOrDefault(path => Directory.Exists(Path.Combine(path, "staged")));
                if (transaction is not null) break;
                Thread.Sleep(5);
            }
            TestAssert.Assert(transaction is not null && !child.HasExited,
                "The anchored-commit worker did not reach its staged copy boundary.");
            TestAssert.Assert(Kill(child.Id, 19) == 0,
                "The anchored-commit worker could not be suspended before its commit.");
            stopped = true;
            var stopDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < stopDeadline && !IsStopped(child.Id)) Thread.Sleep(1);
            TestAssert.Assert(IsStopped(child.Id) && Directory.Exists(transaction)
                && File.Exists(Path.Combine(anchoredDestination, "old.txt")),
                "The anchored-commit worker was not suspended before replacing its destination.");
            Directory.Move(anchoredParent, movedAnchoredParent);
            Directory.CreateDirectory(anchoredDestination);
            File.WriteAllText(Path.Combine(anchoredDestination, "replacement.txt"), "replacement");
            TestAssert.Assert(Kill(child.Id, 18) == 0,
                "The anchored-commit worker could not be resumed.");
            stopped = false;
            var exited = child.WaitForExit(10_000);
            var diagnostics = exited ? child.StandardError.ReadToEnd() : "worker timeout";
            TestAssert.Assert(exited && child.ExitCode == 0,
                $"The anchored-commit worker did not complete successfully: {diagnostics}");
        }
        finally
        {
            TerminateWorker(child, stopped);
        }
    }
    TestAssert.Assert(File.ReadAllText(Path.Combine(anchoredDestination, "replacement.txt")) == "replacement"
        && !File.Exists(Path.Combine(anchoredDestination, "payload-0000.txt"))
        && File.ReadAllText(Path.Combine(movedAnchoredParent, "destination", "payload-0000.txt")) == "0"
        && File.ReadAllText(Path.Combine(movedAnchoredParent, "destination", "payload-1999.txt")) == "1999"
        && !File.Exists(Path.Combine(movedAnchoredParent, "destination", "old.txt")),
        "A parent path replacement redirected the user-execution transaction commit.");

    // Keep the source tree open across a lexical parent replacement. The FIFO blocks the copy
    // after the source directory descriptor has been acquired; after the parent is moved, the
    // worker must continue reading the original tree instead of the replacement path.
    var sourceAnchorParent = Path.Combine(operationRoot, "source-anchor-parent");
    var movedSourceAnchorParent = Path.Combine(operationRoot, "source-anchor-parent-moved");
    var sourceAnchor = Path.Combine(sourceAnchorParent, "source");
    var sourceAnchorDestination = Path.Combine(operationRoot, "source-anchor-destination");
    Directory.CreateDirectory(sourceAnchor);
    File.WriteAllText(Path.Combine(sourceAnchor, "payload.txt"), "original");
    var sourceAnchorFifo = Path.Combine(sourceAnchor, "000-blocked-input");
    if (MkFifo(sourceAnchorFifo, Convert.ToUInt32("600", 8)) != 0)
        throw new IOException($"Could not create the source-anchor test FIFO (errno {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}).");
    using (var child = StartCopyWorker(sourceAnchor, sourceAnchorDestination))
    {
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline && !child.HasExited
                && !Directory.EnumerateDirectories(operationRoot, ".relaxkonos-stage-v1-*.tmp",
                    SearchOption.TopDirectoryOnly).Any(path => Directory.Exists(Path.Combine(path, "staged"))))
                Thread.Sleep(5);
            TestAssert.Assert(!child.HasExited,
                "The source-anchor worker exited before its source parent could be replaced.");
            Directory.Move(sourceAnchorParent, movedSourceAnchorParent);
            Directory.CreateDirectory(sourceAnchor);
            File.WriteAllText(Path.Combine(sourceAnchor, "payload.txt"), "replacement");
            using (var writer = new FileStream(Path.Combine(movedSourceAnchorParent, "source",
                       "000-blocked-input"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                writer.WriteByte(1);
            var exited = child.WaitForExit(10_000);
            var diagnostics = exited ? child.StandardError.ReadToEnd() : "worker timeout";
            TestAssert.Assert(exited && child.ExitCode == 0,
                $"The source-anchor worker did not complete successfully: {diagnostics}");
        }
        finally
        {
            TerminateWorker(child, resume: false);
        }
    }
    TestAssert.Assert(File.ReadAllText(Path.Combine(sourceAnchorDestination, "payload.txt")) == "original"
        && File.ReadAllText(Path.Combine(sourceAnchor, "payload.txt")) == "replacement",
        "A source parent path replacement redirected descriptor-anchored recursive copy.");

    TestAssert.Assert(!Directory.EnumerateFileSystemEntries(operationRoot, ".relaxkonos-*", SearchOption.TopDirectoryOnly).Any(),
        "Linux user file write or recovery left a staging artifact behind.");

    if (Environment.GetEnvironmentVariable("RELAXKONOS_USER_EXECUTION_SECONDARY_ROOT") is { Length: > 0 } secondaryRoot)
    {
        var secondary = Path.Combine(secondaryRoot, "user-execution-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(secondary);
        try
        {
            var crossSource = Path.Combine(operationRoot, "cross-source.txt");
            var crossTarget = Path.Combine(secondary, "cross-target.txt");
            File.WriteAllText(crossSource, "cross-filesystem");
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Move(crossSource, crossTarget, overwrite: false);
            TestAssert.Assert(!File.Exists(crossSource) && File.ReadAllText(crossTarget) == "cross-filesystem",
                "Linux user file move did not complete its staged cross-filesystem fallback.");
        }
        finally { Directory.Delete(secondary, recursive: true); }
    }

    static void WriteTransactionManifest(string transactionRoot, string destination, int processId,
        long processStartUtcTicks)
    {
        File.WriteAllText(Path.Combine(transactionRoot, "manifest"), string.Join('\n',
            "2", processId.ToString(), processStartUtcTicks.ToString(),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFileName(destination))), string.Empty));
    }

    static string TransactionRoot(string parent, int processId, long processStartUtcTicks)
        => Path.Combine(parent,
            $".relaxkonos-stage-v1-{processId}-{processStartUtcTicks}-{Guid.NewGuid():N}.tmp");

    static System.Diagnostics.Process StartCopyWorker(string source, string destination)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(typeof(ServerCoreChecks).Assembly.Location);
        start.ArgumentList.Add("--user-execution-copy-worker");
        start.ArgumentList.Add(source);
        start.ArgumentList.Add(destination);
        return System.Diagnostics.Process.Start(start)
            ?? throw new InvalidOperationException("Could not start the user-execution test worker.");
    }

    static bool IsStopped(int processId)
    {
        try
        {
            return File.ReadLines($"/proc/{processId}/status")
                .Any(line => line.StartsWith("State:", StringComparison.Ordinal)
                    && line.Contains("T (stopped)", StringComparison.Ordinal));
        }
        catch (IOException) { return false; }
    }

    static void TerminateWorker(System.Diagnostics.Process child, bool resume)
    {
        try
        {
            if (child.HasExited) return;
            if (resume) _ = Kill(child.Id, 18);
            child.Kill(entireProcessTree: true);
            child.WaitForExit();
        }
        catch { }
    }
}

/// <summary>
/// The staging primitives a resumable upload depends on: an append must confirm exactly the declared
/// bytes and must never keep a partial chunk, and the commit must stay a same-directory rename.
/// </summary>
internal static void VerifyLinuxUserStagingOperations(string root)
{
    if (!OperatingSystem.IsLinux()) return;
    var operationRoot = Path.Combine(root, "linux-user-staging");
    Directory.CreateDirectory(operationRoot);
    var staging = Path.Combine(operationRoot, ".big.iso.9f2c1a.rkup");
    var destination = Path.Combine(operationRoot, "big.iso");

    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateStagingFile(staging);
    TestAssert.Assert(File.Exists(staging) && new FileInfo(staging).Length == 0,
        "Creating a staging file did not produce an empty file.");
    var reusedRejected = false;
    try { RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateStagingFile(staging); }
    catch (IOException) { reusedRejected = true; }
    TestAssert.Assert(reusedRejected, "An existing staging file must not be reused silently.");

    TestAssert.Assert(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.AppendStaging(staging, 0, 4,
            [1, 2, 3, 4]) == 4,
        "Appending the first staging chunk did not report the confirmed length.");
    // An attempt interrupted before the session index advanced leaves unconfirmed bytes behind. The next
    // append must discard them rather than write after them, or a resumed upload would corrupt the file.
    File.AppendAllText(staging, "stale");
    TestAssert.Assert(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.AppendStaging(staging, 4, 2,
                [5, 6]) == 6
        && File.ReadAllBytes(staging).SequenceEqual<byte>([1, 2, 3, 4, 5, 6]),
        "A staging append did not discard unconfirmed bytes beyond the confirmed offset.");
    TestAssert.Assert(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.StagingLength(staging) == 6,
        "Staging length did not report the confirmed length.");
    TestAssert.Assert(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.StagingLength(destination) == -1,
        "Staging length must report -1 for a file that does not exist.");
    var mismatchRejected = false;
    try { RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.AppendStaging(staging, 6, 4, [1, 2]); }
    catch (ArgumentException) { mismatchRejected = true; }
    TestAssert.Assert(mismatchRejected,
        "A staging chunk whose size disagrees with its declaration was accepted.");

    RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CommitStagingFile(staging, destination);
    TestAssert.Assert(!File.Exists(staging)
        && File.ReadAllBytes(destination).SequenceEqual<byte>([1, 2, 3, 4, 5, 6]),
        "Committing a staging file did not rename it onto its destination.");

    TestAssert.Assert(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.DeleteStagingFile(destination)
        && !File.Exists(destination) && RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.DeleteStagingFile(destination),
        "Deleting a staging file must remove it and must not fail when it is already gone.");
    Directory.CreateDirectory(destination);
    var child = Path.Combine(destination, "keep.txt");
    File.WriteAllText(child, "keep");
    TestAssert.Assert(!RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.DeleteStagingFile(destination)
        && File.ReadAllText(child) == "keep", "A directory replacing a staging file must survive cleanup.");
}

[System.Runtime.InteropServices.DllImport("libc.so.6", EntryPoint = "mkfifo", SetLastError = true)]
private static extern int MkFifo(string path, uint mode);
[System.Runtime.InteropServices.DllImport("libc.so.6", EntryPoint = "kill", SetLastError = true)]
private static extern int Kill(int processId, int signal);
[System.Runtime.InteropServices.DllImport("libc.so.6", EntryPoint = "geteuid")]
private static extern uint GetEffectiveUserId();
}
