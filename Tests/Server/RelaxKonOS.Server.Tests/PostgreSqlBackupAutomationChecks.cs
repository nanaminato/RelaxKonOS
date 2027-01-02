using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Server.Storage.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.ServerModule.Database.Contracts;

internal static class PostgreSqlBackupAutomationChecks
{
    public static async Task RunAsync()
    {
        var count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS PostgreSQL automation "+label);count++;}
        var executionAssembly = typeof(PostgreSqlBackupScheduler).Assembly;
        Check(executionAssembly == typeof(PostgreSqlBackupScheduleHost).Assembly,
            "scheduler belongs to the Core lifetime that owns durable backup dispatch");
        var root=Path.Combine(Path.GetTempPath(),"rk-db07-"+Guid.NewGuid().ToString("N"));
        var env=new EnvironmentFixture(root);var clock=new Clock();
        var policy=new PostgreSqlBackupSchedule(Guid.NewGuid(),true,24,2,false,"16.15",clock.Now);
        var state=new PostgreSqlState(true,true,true,"16.15",10,Guid.NewGuid(),55432,false,false,null,null,null,BackupSchedule:policy);
        var dispatched=new List<Guid>();var fail=false;
        var transport=new Transport(r=>
        {
            if(r.Operation==PrivilegedOperationKind.PostgreSqlExecute)
            {
                dispatched.Add(r.OperationId!.Value);
                if(fail)return new(false,Error:"database.backup_changed");
                state=state with {CommittedOperationId=r.OperationId};
            }
            return new(true,OutputBase64:Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state with {CommittedOperationId=r.OperationId==state.CommittedOperationId?r.OperationId:null})));
        });
        var adapter=new PostgreSqlComponentAdapter(transport);var credentials=new PostgreSqlCredentialStore(env,new EphemeralDataProtectionProvider());
        var service=new PostgreSqlBackupAutomationInstallationService(transport,adapter,credentials);
        var normal=new PostgreSqlMaintenanceInstallationService(transport,adapter,credentials);
        var configuration=new PostgreSqlInstallationRequest(true,Maintenance:new(PostgreSqlMaintenanceAction.ConfigureBackupSchedule,state.InstanceId!.Value,state.Revision,Schedule:new(true,24,2,false)));
        Check(service.Validate(InstallationOperationKind.Configure,JsonSerializer.SerializeToElement(configuration),"key") is PostgreSqlInstallationRequest,"typed ongoing grant admitted by dedicated service");
        foreach(var request in new[]{configuration,PostgreSqlBackupSchedulePolicy.Request(state.InstanceId.Value,policy)})
        {
            var rejected=false;try{normal.Validate(InstallationOperationKind.Configure,JsonSerializer.SerializeToElement(request),"key");}catch(InstallationException){rejected=true;}
            Check(rejected,"ordinary maintenance cannot configure or dispatch a schedule");
        }
        foreach(var request in new[]{configuration with {Maintenance=configuration.Maintenance! with {Schedule=new(true,0,2,false)}},configuration with {Maintenance=configuration.Maintenance! with {Schedule=new(true,24,0,false)}}})
            Check(!PostgreSqlMaintenanceValidation.Valid(request.Maintenance!),"invalid cadence or retention rejected");
        Check(RelaxKonOS.Server.Endpoints.InstallationEndpoints.Capability(InstallationServiceId.PostgreSqlBackupAutomation)==HostElevationCapability.DatabaseBackupAutomation,"ongoing authority is separately elevated");
        var current=new PostgreSqlBackup(Guid.NewGuid(),"16.15",clock.Now,"digest",true,true);
        var future=new PostgreSqlBackup(Guid.NewGuid(),"16.15",clock.Now.AddDays(3),"digest",true,true);
        var manual=current with {Id=Guid.NewGuid(),Automatic=false};
        Check(PostgreSqlBackupSchedulePolicy.Obsolete([future,current,manual],current.Id,1).Single().Id==future.Id,"clock rollback cannot evict the just-verified copy or a manual copy");
        var proofRequired=false;try{PostgreSqlBackupSchedulePolicy.Obsolete([future,manual],current.Id,1);}catch(InvalidOperationException){proofRequired=true;}
        Check(proofRequired,"retention cannot run without a newly verified automatic copy");
        Directory.CreateDirectory(root);
        await using var services = new ServiceCollection().AddDbContext<RelaxKonOsDbContext>(builder =>
            builder.UseSqlite($"Data Source={Path.Combine(root, "claims.db")};Pooling=False")).BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var coordinator=new InstallationCoordinator(new(env),[service],new Lifetime());await coordinator.StartAsync(default);
        var backupHost = new PostgreSqlBackupScheduleHost(transport, coordinator, scopes, clock);
        using var scheduler=new PostgreSqlBackupScheduler(backupHost,NullLogger<PostgreSqlBackupScheduler>.Instance,clock);
        try
        {
            state=state with {BackupSchedule=policy with {Enabled=false}};
            Check(await scheduler.TickAsync(default) is null&&dispatched.Count==0,"disabled grant never dispatches");
            state=state with {BackupSchedule=policy with {NextDueAt=clock.Now.AddHours(1)}};
            Check(await scheduler.TickAsync(default) is null,"future slot and backward clock do not dispatch");
            state=state with {BackupSchedule=policy,PendingOperationId=Guid.NewGuid()};
            Check(await scheduler.TickAsync(default) is null,"other native pending work blocks scheduled dispatch");
            state=state with {PendingOperationId=null};
            Check(await backupHost.TryStartScheduledOperationAsync(state.InstanceId.Value, Guid.NewGuid(),
                policy.NextDueAt, default) is null && dispatched.Count == 0, "Core refuses stale schedule identity");
            var first=await scheduler.TickAsync(default);await Complete(coordinator,first!.OperationId);
            Check(coordinator.Get(first.OperationId)!.Operation.State==InstallationOperationState.Succeeded,"shared queue commits helper receipt");
            async Task<BackupClaimRow?> Claim(PostgreSqlBackupSchedule schedule)
            {
                await using var scope = scopes.CreateAsyncScope();
                return await new PostgreSqlBackupClaimLedger(scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>())
                    .InspectSlotAsync(schedule.Id, state.InstanceId.Value, schedule.NextDueAt, default);
            }
            state=state with {Revision=99};
            var repeat=await scheduler.TickAsync(default);
            Check(repeat!.OperationId==first.OperationId&&dispatched.Count==1,"same UTC slot retains operation identity across ordinary revisions");
            Check(PostgreSqlObservation.Capture(state, backupHost).ToPublicState().ScheduledOperation?.OperationId==first.OperationId,
                "client projection exposes the scheduled operation through the read-only ledger");
            Check(PostgreSqlBackupSchedulePolicy.NextDue(clock.Now.AddDays(8),24)==clock.Now.AddDays(9),"missed intervals coalesce without a backlog");
            Check(await Claim(policy) is { State: "Pending" } pending && pending.OperationId == first.OperationId,
                "accepted ID is reserved and queue success alone does not certify a backup");
            await coordinator.StopAsync(default);
            coordinator=new(new(env),[service],new Lifetime());await coordinator.StartAsync(default);
            using var reopened=new PostgreSqlBackupScheduler(new PostgreSqlBackupScheduleHost(transport, coordinator, scopes, clock),NullLogger<PostgreSqlBackupScheduler>.Instance,clock);
            Check((await reopened.TickAsync(default))!.OperationId==first.OperationId&&dispatched.Count==1,"reopened Core ledger does not duplicate accepted slot");
            async Task<bool> UnverifiedAsync(PostgreSqlBackupScheduler worker)
            {
                try { await worker.TickAsync(default); return false; }
                catch (PostgreSqlBackupHostUnavailableException) { return true; }
            }
            var digest = new string('A',64);
            state = state with { BackupSchedule = policy with { NextDueAt = clock.Now.AddHours(24),
                LastOperationId = first.OperationId, LastOutcome = "database.backup_schedule_verified" },
                Backups = [current with {Id = first.OperationId, ManifestHash = digest, Automatic = false}] };
            Check(await UnverifiedAsync(reopened) && await Claim(policy) is {State:"Pending"},
                "manual copy cannot certify scheduled backup");
            var offlineHost = new PostgreSqlBackupScheduleHost(transport, coordinator, scopes, clock, offline: true);
            Task<int> VerifyReceipt() => RelaxKonOS.Server.Startup.PostgreSqlBackupHost.VerifyAcceptedAsync(
                offlineHost, scopes, first.OperationId);
            state = state with { Backups = [] };
            Check(await VerifyReceipt() == 75 && await Claim(policy) is { State: "Pending" },
                "offline post-dispatch missing proof returns unverified after policy advances");
            var duplicate = current with { Id = first.OperationId, ManifestHash = digest };
            state = state with { Backups = [duplicate, duplicate] };
            Check(await VerifyReceipt() == 75 && await Claim(policy) is { State: "Pending" },
                "duplicate backup evidence cannot certify a slot");
            state = state with { Backups = [current with {Id = first.OperationId, ManifestHash = digest}] };
            await using (var faults = scopes.CreateAsyncScope())
            {
                var ledger = faults.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
                var ticks = policy.NextDueAt.UtcTicks;
                await ledger.Database.ExecuteSqlRawAsync("ALTER TABLE db_backup_executors DROP COLUMN DueAtUtcTicks");
                Check(await UnverifiedAsync(reopened) && await Claim(policy) is { State: "Pending", DueAtUtcTicks: null } &&
                    dispatched.Count == 1, "schema upgrade preserves pending ownership without inventing precise timestamps");
                foreach (var bad in new long?[] { ticks + 1, null, long.MaxValue })
                {
                    await ledger.Database.ExecuteSqlInterpolatedAsync($"UPDATE db_backup_executors SET DueAtUtcTicks={bad}");
                    Check(await UnverifiedAsync(reopened) && await Claim(policy) is { State: "Pending" } &&
                        dispatched.Count == 1, "missing or changed exact due evidence keeps verified receipt pending");
                }
                await ledger.Database.ExecuteSqlInterpolatedAsync($"UPDATE db_backup_executors SET DueAtUtcTicks={ticks}");
                var other = policy with { Id = Guid.NewGuid() };
                await ledger.Database.ExecuteSqlInterpolatedAsync($"UPDATE db_backup_claims SET ScheduleId={other.Id}");
                Check(await UnverifiedAsync(reopened) && await Claim(other) is { State: "Pending" } &&
                    dispatched.Count == 1, "different policy cannot use the same operation and verified manifest");
                await ledger.Database.ExecuteSqlInterpolatedAsync($"UPDATE db_backup_claims SET ScheduleId={policy.Id}");
            }
            Check(await VerifyReceipt() == 0 && await reopened.TickAsync(default) is null && await Claim(policy) is {State:"Completed"} done &&
                done.ManifestDigest == digest && done.OperationId == first.OperationId,
                "advanced schedule reconciles verified manifest against original operation after restart");
            await using var inspection = scopes.CreateAsyncScope();
            var db = inspection.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
            async Task<bool> Owns(string executor, Guid id) => await db.Database.SqlQuery<int>($"""
                SELECT 1 AS Value FROM db_backup_executors
                WHERE InstanceId={state.InstanceId.Value} AND ExecutorId={executor} AND OperationId={id}
                """).AnyAsync();
            Check(await Owns("postgresql.core", first.OperationId), "Core owner persists across restart");
            using var offline = new PostgreSqlBackupScheduler(
                new PostgreSqlBackupScheduleHost(transport, coordinator, scopes, clock, offline: true),
                NullLogger<PostgreSqlBackupScheduler>.Instance, clock);
            fail=true;state=state with {BackupSchedule=policy with {Id=Guid.NewGuid()}};
            var acceptedTicks = policy.NextDueAt.UtcTicks;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE db_backup_executors SET DueAtUtcTicks={acceptedTicks + TimeSpan.TicksPerSecond}");
            Check(await UnverifiedAsync(offline) && await UnverifiedAsync(reopened) &&
                await Claim(state.BackupSchedule!) == null && dispatched.Count == 1,
                "wrong owner slot prevents both takeover and same-executor dispatch");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM db_backup_executors");
            Check(await UnverifiedAsync(offline) && await Claim(state.BackupSchedule!) == null && dispatched.Count == 1,
                "missing executor after completed backup cannot become first admission");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO db_backup_executors(InstanceId,OperationId,ExecutorId,DueAtUtcTicks)
                VALUES ({state.InstanceId.Value},{first.OperationId},'postgresql.core',{acceptedTicks})
                """);
            var later = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO db_backup_claims (ScheduleId,InstanceId,DueAtUtc,OperationId,State,ManifestDigest)
                VALUES ({policy.Id},{state.InstanceId.Value},{policy.NextDueAt.ToUnixTimeSeconds() + 1},{later},'Failed',NULL)
                """);
            Check(await UnverifiedAsync(offline) && await Claim(state.BackupSchedule!) == null && dispatched.Count == 1,
                "superseded executor cannot authorize a replacement policy");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM db_backup_claims WHERE OperationId={later}");
            var unrelated = Guid.NewGuid();
            Check(new PostgreSqlBackupClaimLedger(db).TryClaim(Guid.NewGuid(), unrelated, clock.Now, Guid.NewGuid()),
                "independent instance has its own unresolved reservation");
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER change_owner AFTER UPDATE ON db_backup_executors
                BEGIN UPDATE db_backup_executors SET ExecutorId='postgresql.core'; END;
                """);
            var unverified = false;
            try { await offline.TickAsync(default); }
            catch (PostgreSqlBackupHostUnavailableException) { unverified = true; }
            Check(unverified && dispatched.Count == 1 && await Claim(state.BackupSchedule!) == null &&
                await Owns("postgresql.core", first.OperationId), "failed owner readback rolls back slot and dispatch");
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER change_owner");
            var failed=await offline.TickAsync(default);await Complete(coordinator,failed!.OperationId);
            Check(dispatched.Count == 2 && await Owns("postgresql.offline", failed.OperationId),
                "different instance pending evidence does not block verified takeover");
            var failedTicks = state.BackupSchedule!.NextDueAt.UtcTicks;
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE db_backup_executors SET DueAtUtcTicks={failedTicks + 1}");
            Check(await UnverifiedAsync(reopened) && await Claim(state.BackupSchedule) is { State: "Pending" } &&
                dispatched.Count == 2, "failed queue receipt cannot settle a different tick");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE db_backup_executors SET DueAtUtcTicks={failedTicks}");
            var again=await reopened.TickAsync(default);
            Check(again!.OperationId==failed.OperationId&&dispatched.Count==2,"failed slot is visible and never bypassed by automatic retries");
            Check(await Claim(state.BackupSchedule!) is {State:"Failed"} failure && failure.OperationId == failed.OperationId,
                "failed dispatch settles its original claim");
            Check(await Owns("postgresql.offline", failed.OperationId),
                "policy replacement transfers ownership, replay from Core does not take it back");
            fail=false;
            var resumed = policy with { Id = Guid.NewGuid() };
            state = state with { BackupSchedule = resumed };
            var returned = await reopened.TickAsync(default);
            await Complete(coordinator, returned!.OperationId);
            Check(await Owns("postgresql.core", returned.OperationId) && dispatched.Count == 3,
                "Core takes back the next slot after confirmed failure");
            state = state with { BackupSchedule = resumed with { NextDueAt = clock.Now.AddHours(1),
                LastOperationId = returned.OperationId, LastOutcome = "database.backup_schedule_verified" },
                Backups = [current with { Id = returned.OperationId, ManifestHash = digest }] };
            Check(await offline.TickAsync(default) == null && await Claim(resumed) is { State: "Completed" } &&
                await Owns("postgresql.core", returned.OperationId), "reconciliation does not transfer ownership");
            var orphan = policy with { Id = Guid.NewGuid() };
            state = state with { BackupSchedule = orphan };
            await using (var scope = scopes.CreateAsyncScope())
                new PostgreSqlBackupClaimLedger(scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>())
                    .TryClaim(orphan.Id,state.InstanceId.Value,orphan.NextDueAt,Guid.NewGuid());
            Check(await UnverifiedAsync(reopened) && dispatched.Count == 3,
                "reservation without durable acceptance remains blocked");
            clock.Now = clock.Now.AddHours(24);
            foreach (var changed in new[] { orphan with {NextDueAt = clock.Now}, orphan with {Id = Guid.NewGuid()} })
            {
                state = state with { BackupSchedule = changed };
                var blocked = false;
                try { await offline.TickAsync(default); }
                catch (PostgreSqlBackupHostUnavailableException) { blocked = true; }
                Check(blocked && dispatched.Count == 3 && await Claim(changed) is null &&
                    await Owns("postgresql.core", returned.OperationId),
                    "unresolved reservation blocks later slots and replacement policies before publication");
            }
            state=state with {PendingOperationId=Guid.NewGuid(),PendingMaintenance=PostgreSqlBackupSchedulePolicy.Request(state.InstanceId.Value,policy).Maintenance};
            var denied=false;try{await normal.StartAsync(InstallationOperationKind.Repair,new PostgreSqlInstallationRequest(true,RecoverOperationId:state.PendingOperationId),"actor",new Progress(),default);}catch(InstallationException){denied=true;}
            Check(denied,"ordinary recovery cannot consume ongoing backup authority");
        }
        finally{await coordinator.StopAsync(default);if(Directory.Exists(root))Directory.Delete(root,true);}
        Console.WriteLine("PostgreSQL automation checks: "+count);
    }
    private static async Task Complete(InstallationCoordinator coordinator,Guid id)
    {
        var deadline=DateTime.UtcNow.AddSeconds(10);
        while(coordinator.Get(id)!.Operation.State is InstallationOperationState.Queued or InstallationOperationState.Running)
        {if(DateTime.UtcNow>deadline)throw new Exception("queue timeout");await Task.Delay(10);}
    }
    private sealed class Clock:TimeProvider{public DateTimeOffset Now=new(2026,11,17,1,0,0,TimeSpan.Zero);public override DateTimeOffset GetUtcNow()=>Now;}
    private sealed class EnvironmentFixture(string root):IHostEnvironment
    {public string EnvironmentName{get;set;}="Test";public string ApplicationName{get;set;}="DB07";public string ContentRootPath{get;set;}=root;public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();}
    private sealed class Lifetime:IHostApplicationLifetime{public CancellationToken ApplicationStarted=>default;public CancellationToken ApplicationStopping=>default;public CancellationToken ApplicationStopped=>default;public void StopApplication(){}}
    private sealed class Transport(Func<PrivilegedOperationRequest,PrivilegedOperationResult> reply):IPrivilegedOperationTransport
    {public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,CancellationToken ct=default)=>Task.FromResult(reply(request));}
    private sealed class Progress:IInstallationProgress{public Guid OperationId=>Guid.NewGuid();public Task ReportAsync(InstallationProgress progress,CancellationToken ct=default)=>Task.CompletedTask;}
}
