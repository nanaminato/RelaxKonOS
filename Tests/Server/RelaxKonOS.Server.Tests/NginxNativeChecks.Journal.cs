using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private static void PublishRecord(NginxDirectorySource store, string path, byte[] bytes, Action beforeCommit)
    {
        if (OperatingSystem.IsWindows()) store.CreateWindowsJournalFile(path, bytes, beforeCommit);
        else if (OperatingSystem.IsLinux()) ProtectedHostJournal.PublishLinux(path, bytes, beforeCommit);
        else throw new PlatformNotSupportedException();
    }

    internal static void InterruptReceipt(Guid run)
    {
        var root = Path.Combine(Path.GetTempPath(), "journal-" + run.ToString("N"));
        var store = new NginxDirectorySource([root]);
        var key = ProtectedHostJournal.LoadKey(Path.Combine(root, ".journal.key"));
        using var journal = new ProtectedHostJournal("test/", root, key, () => { },
            createNew: (path, bytes) => PublishRecord(store, path, bytes, () => Environment.Exit(73)));
        journal.Create("interrupted.receipt", "candidate");
        throw new Exception("Expected child process exit before commit.");
    }

    private static void CheckProcessExit(Guid run, ProtectedHostJournal journal)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(NginxNativeChecks).Assembly.Location);
        start.ArgumentList.Add("--nginx-journal-exit");
        start.ArgumentList.Add(run.ToString("N"));
        using var child = System.Diagnostics.Process.Start(start) ?? throw new IOException();
        if (!child.WaitForExit(30000))
        {
            child.Kill();
            child.WaitForExit();
            throw new TimeoutException();
        }
        TestAssert.Assert(child.ExitCode == 73 && journal.Read<string>("interrupted.receipt") == null &&
            journal.Read<string>("pending") == "committed", "Process exit damaged the pending slot or published a partial receipt.");
        journal.Create("interrupted.receipt", "confirmed");
        TestAssert.Assert(journal.Read<string>("interrupted.receipt") == "confirmed", "Reconciliation slot unavailable after exit.");
        Console.WriteLine("PASS host journal writer process exited before commit, pending preserved and receipt slot reusable.");
    }

    internal static void Journal()
    {
        var run = Guid.NewGuid();
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "journal-" + run.ToString("N")));
        try
        {
            var root = directory.FullName;
            var keyPath = Path.Combine(root, ".journal.key");
            try { ProtectedHostJournal.LoadKey(keyPath); throw new Exception("Missing journal key was synthesized."); }
            catch (FileNotFoundException) { }
            TestAssert.Assert(!Directory.EnumerateFileSystemEntries(root).Any(), "A key read must never create a file.");
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;

            var store = new NginxDirectorySource([root]);
            var interrupt = true;
            var beforeCommit = 0;
            void Publish(string path, byte[] bytes)
            {
                var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
                PublishRecord(store, path, bytes, () =>
                {
                    beforeCommit++;
                    TestAssert.Assert(previous == null ? !File.Exists(path) : previous.SequenceEqual(File.ReadAllBytes(path)),
                        "Uncommitted bytes changed the published record.");
                    if (interrupt) throw new OperationCanceledException();
                });
            }
            try { ProtectedHostJournal.LoadOrCreateKey(keyPath, Publish); throw new Exception("Interrupted key creation succeeded."); }
            catch (OperationCanceledException) { }
            TestAssert.Assert(beforeCommit == 1 && !Directory.EnumerateFileSystemEntries(root).Any(), "Partial key after rollback.");
            interrupt = false;
            var key = ProtectedHostJournal.LoadOrCreateKey(keyPath, Publish);
            using var journal = new ProtectedHostJournal("test/", root, key, () => { }, createNew: Publish);
            foreach (var name in new[] { "pending", Guid.NewGuid().ToString("N") + ".receipt" })
            {
                var index = beforeCommit;
                interrupt = true;
                try { journal.Create(name, "interrupted"); throw new Exception("Interrupted publication succeeded."); }
                catch (OperationCanceledException) { }
                TestAssert.Assert(beforeCommit == index + 1 && journal.Read<string>(name) == null,
                    "Rollback must leave the slot available.");
                interrupt = false;
                journal.Create(name, "committed");
                try { journal.Create(name, "replacement"); throw new Exception("Duplicate publication succeeded."); }
                catch (IOException) { }
                using var reader = new ProtectedHostJournal("test/", root, ProtectedHostJournal.LoadKey(keyPath), () => { });
                TestAssert.Assert(reader.Read<string>(name) == "committed", "Independent reader lost the original record.");
            }
            CheckProcessExit(run, journal);
            if (OperatingSystem.IsLinux())
            {
                using var production = new ProtectedHostJournal("test/", root, key, () => { });
                production.Create("private.permit", "approved");
                TestAssert.Assert(production.Read<string>("private.permit") == "approved" &&
                    Directory.EnumerateFiles(root).Count() == 5, "Unexpected Linux journal files.");
                foreach (var path in Directory.EnumerateFiles(root))
                    TestAssert.Assert(File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
                        "Unexpected Linux journal permissions.");
                Console.WriteLine("PASS Linux private key, snapshot, permit and receipts mode 0600 with no staged names.");
            }
            Console.WriteLine("PASS host journal creation, pre-commit interruption, independent readback and duplicate refusal.");
        }
        finally { directory.Delete(true); }
    }
}
