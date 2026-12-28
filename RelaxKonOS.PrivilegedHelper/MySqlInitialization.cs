using System.Text;
using RelaxKonOS.ManagedRuntimes.MySql;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    private static void MyRequireAbsent(string path)
    {
        PgNoLinks(path);
        if (File.Exists(path) || Directory.Exists(path)) throw new PgFailure("database.external_installation");
    }

    private static async Task<string?> MyEmptyDirectoryProof(MyLedger ledger, MySqlBootstrapInstance plan)
    {
        MyRequireAbsent(MyUnit(plan));
        MyRequireAbsent(plan.SocketDirectory);
        PgNoLinks(plan.DataDirectory);
        var account = (await PgRun("/usr/bin/getent", ["passwd", MyUser])).Output.Trim();
        var fields = account.Split(':');
        if (fields.Length != 7 || fields[0] != MyUser || fields[6] != "/usr/sbin/nologin" ||
            !uint.TryParse(fields[2], out var uid) || uid == 0 || !uint.TryParse(fields[3], out var gid) || gid == 0)
            throw new PgFailure("database.state_untrusted");
        var group = (await PgRun("/usr/bin/getent", ["group", MyUser])).Output.Trim();
        var members = group.Split(':');
        if (members.Length != 4 || members[0] != MyUser || members[2] != fields[3] || members[3].Length != 0)
            throw new PgFailure("database.state_untrusted");
        var stat = (await PgRun("/usr/bin/stat", ["-c", "%u:%g:%a:%d:%i:%w", plan.DataDirectory])).Output.Trim();
        if (!stat.StartsWith($"{uid}:{gid}:700:", StringComparison.Ordinal) ||
            Directory.EnumerateFileSystemEntries(plan.DataDirectory).Any())
            throw new PgFailure("database.instance_invalid");
        // Inodes may be reused. Without a birth timestamp we cannot prove directory continuity.
        if (stat.EndsWith(":-", StringComparison.Ordinal)) return null;
        return PgHash(Encoding.UTF8.GetBytes($"{ledger.Pending!.Id:N}\n{plan.Id:N}\n{ledger.Revision}\n{ledger.Version}\n{account}\n{group}\n{stat}"));
    }

    private static async Task<MyLedger> MyInitializeData(MyLedger ledger, MySqlBootstrapInstance plan)
    {
        var pending = ledger.Pending!;
        if (pending.Phase == "Prepared")
        {
            await MyPreflight(ledger, MySqlAction.Initialize);
            MyRequireAbsent(MyUnit(plan));
            MyRequireAbsent(plan.SocketDirectory);
            MyRequireAbsent(plan.DataDirectory);
            ledger = MyPhase(ledger, "InitializeDispatched");
            await PgRun("/usr/sbin/useradd", ["--system", "--user-group", "--no-create-home", "--shell", "/usr/sbin/nologin", MyUser]);
            await PgRun("/usr/bin/install", ["-d", "-m", "0700", "-o", MyUser, "-g", MyUser, plan.DataDirectory]);
        }
        else
        {
            await MyVerifyPackages(ledger.Version);
            await MyMaintenanceInventory(plan);
        }

        var proof = await MyEmptyDirectoryProof(ledger, plan);
        if (pending.Phase == "InitializeRetryable")
        {
            if (pending.EmptyDirectoryProof != proof) throw new PgFailure("database.instance_invalid");
            ledger = MySave(ledger with { Pending = pending with { Phase = "InitializeDispatched", EmptyDirectoryProof = null } });
        }
        var result = await PgRun("/usr/sbin/runuser", ["-u", MyUser, "--", MySqlBootstrapPolicy.Server, .. plan.InitializeArguments],
            allowFailure: true, minutes: 5);
        if (result.Code == 0) return MyPhase(ledger, "Initialized");

        // Only an observed command failure with the same empty directory can be retried.
        // A timeout, process loss or partial initialization leaves the dispatch indeterminate.
        if (result.Code == 1 && proof is not null && await MyEmptyDirectoryProof(ledger, plan) == proof)
            MySave(ledger with { Pending = pending with { Phase = "InitializeRetryable", EmptyDirectoryProof = proof } });
        throw new PgFailure("database.recovery_required");
    }
}
