using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class SubscriptionHandoffChecks
{
    internal static async Task RunAsync(DbContextOptions<RelaxKonOsDbContext> options)
    {
        var task = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero);
        static Task<bool> Ready(CancellationToken ct) => Task.FromResult(true);

        async Task<bool> Claim(int hour, bool offline, Guid operation, Func<CancellationToken, Task<bool>>? ready = null,
            CancellationToken ct = default)
        {
            await using var db = new RelaxKonOsDbContext(options);
            return await SubscriptionSlotHandoff.ClaimAsync(db, task, start.AddHours(hour), offline, operation, ready ?? Ready, ct);
        }

        await using var reader = new RelaxKonOsDbContext(options);
        var rows = new ContinuousTaskClaims(reader);
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        TestAssert.Assert(await Claim(0, false, first) && !await Claim(1, true, next)
            && await rows.CompleteSlotAsync(first, false, default), "Pending Core download permitted an offline handoff.");
        TestAssert.Assert(!await Claim(1, true, first) && !await Claim(1, true, next, _ => Task.FromResult(false)),
            "Reused operation or revoked grant activated an executor.");
        var checks = 0;
        TestAssert.Assert(!await Claim(1, true, next, _ => Task.FromResult(++checks == 1)) && checks == 2
            && await rows.InspectSlotAsync(task, start.AddHours(1), default) == null,
            "Lost readiness during activation left a claim behind.");
        using var cancel = new CancellationTokenSource();
        checks = 0;
        try
        {
            await Claim(1, true, next, _ =>
            {
                if (++checks == 2) cancel.Cancel();
                return Task.FromResult(true);
            }, cancel.Token);
            throw new Exception("A cancelled transfer returned normally.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        TestAssert.Assert(await rows.InspectSlotAsync(task, start.AddHours(1), default) == null &&
            await rows.InspectSlotAsync(task, start, default) is { State: "Failed", ExecutorId: "mihomo.fetch.core" },
            "Cancellation changed the last durable owner.");

        TestAssert.Assert(await Claim(1, true, next) && !await Claim(1, false, Guid.NewGuid())
            && await rows.PendingAsync(task, default) is [{ ExecutorId: "mihomo.fetch.offline" }],
            "Competing Core claim after offline activation.");
        await reader.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE p4_task_claims SET ExecutorId='mihomo.draft.offline', State='Completed' WHERE OperationId={next}
            """);
        await reader.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE p4_task_claims SET SlotUtc=SlotUtc+1 WHERE OperationId={first}
            """);
        var readiness = 0;
        TestAssert.Assert(!await Claim(2, false, Guid.NewGuid(), _ => Task.FromResult(++readiness > 0)) && readiness == 0,
            "A malformed earlier claim was hidden by a later valid receipt.");
        await reader.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE p4_task_claims SET SlotUtc=SlotUtc-1 WHERE OperationId={first}
            """);
        Console.WriteLine("PASS subscription handoff rejects invalid history before executor readiness.");
        TestAssert.Assert(!await Claim(-1, false, Guid.NewGuid()), "Clock reversal allowed a historical slot.");
        var contenders = await Task.WhenAll(Task.Run(() => Claim(2, false, Guid.NewGuid())),
            Task.Run(() => Claim(2, true, Guid.NewGuid())));
        TestAssert.Assert(contenders.Count(x => x) == 1 && await rows.PendingAsync(task, default) is [var winner] &&
            winner.ExecutorId == SubscriptionSchedule.FetchExecutor(contenders[1]), "Two owners acquired one UTC slot.");

        foreach (var owner in new[] { "unknown", "mihomo.fetch.offline" })
        {
            await reader.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE p4_task_claims SET State='Completed', ExecutorId={owner} WHERE TaskId={task} AND State='Pending'
                """);
            TestAssert.Assert(!await Claim(3, false, Guid.NewGuid()), "Unsupported prior execution evidence accepted.");
            await reader.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE p4_task_claims SET State='Pending' WHERE TaskId={task} AND SlotUtc={start.AddHours(2).ToUnixTimeSeconds()}
                """);
        }
        Console.WriteLine("PASS subscription handoff, readiness loss, cancellation, slot race and clock reversal.");
    }
}
