using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Tunnels;

internal static class FrpcAccessChecks
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task RunAsync(string root)
    {
        foreach (var access in new[] { "read", "bind", "publish", "stop", "", "Bind", null })
        {
            if (FrpcObservationEndpoints.SupportsGrant(FrpcOwner.LinuxSystemd, access) != (access is "read" or "bind" or "publish")
                || FrpcObservationEndpoints.SupportsGrant(FrpcOwner.WindowsComponent, access) != (access is "read" or "bind")
                || FrpcObservationEndpoints.SupportsGrant(FrpcOwner.ServerChild, access))
                throw new Exception("Unexpected FRPC grant for an independent service.");
        }
        var clock = new Clock();
        var user = new ObservationScope("host", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "tunnels", ObservationPolicy.Tunnels, null);
        var admin = user with { SubjectId = Guid.NewGuid() };
        var target = new FrpcTarget(FrpcOwner.ServerChild, Guid.NewGuid().ToString("N"));
        var assignment = new FrpcAssignment(user, target, FrpcAccess.Read | FrpcAccess.Bind, clock.Now.AddHours(1));
        var observer = new FrpcObserver(new FrpcObservationChecks());
        var profile = new TunnelServerProfile { Id = Guid.NewGuid(), Name = "draft", UserId = user.SubjectId.ToString("D"),
            Host = "edge.example.test", Revision = 1 };
        RelaxKonOsDbContext Open(string file = "access.db") => new(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, file), ForeignKeys = true,
                Pooling = false }.ToString()).Options);
        Task<bool> Allow(ObservationScope actor, FrpcAssignment value, CancellationToken _) =>
            Task.FromResult(actor == admin && value.Recipient == user && value.Target == target);
        Task<bool> Manage(CancellationToken _) => Task.FromResult(true);
        Task<bool> Revoke(ObservationScope actor, ObservationScope recipient, FrpcTarget t, CancellationToken _) =>
            Task.FromResult(actor == admin && recipient == user && t == target);
        Guid generation, binding;
        FrpcBindIntent intent;
        await using (var db = Open())
        {
            await db.Database.EnsureCreatedAsync();
            var store = new FrpcAccessStore(db, clock);
            await store.ProvisionAsync(default);
            if (await store.AssignAsync(user, assignment, Allow, default) != null ||
                await store.AuthorizeAsync(user, target, default) != null) throw new Exception("Self grant accepted");
            generation = await store.AssignAsync(admin, assignment, Allow, default) ?? throw new Exception("Grant failed");
            if (await store.AssignAsync(admin, assignment, Allow, default) != generation ||
                await store.AssignAsync(admin, assignment with { RequestId = Guid.NewGuid() }, Allow, default) != null)
                throw new Exception("Implicit grant replacement");
            foreach (var other in new[] { admin, user with { HostId = "other" }, user with { AppId = "other" },
                user with { WorkspaceId = Guid.NewGuid() }, user with { DeviceId = Guid.NewGuid() } })
                if (await store.AuthorizeAsync(other, target, default) != null) throw new Exception("Principal crossed");
            var native = await observer.ReadAsync(user, target, store.AuthorizeAsync, null, default)
                ?? throw new Exception("No observation without a draft");
            intent = new(profile.Id, 1, native.Instance.InstanceRef, native.Instance.Revision);
            db.TunnelServerProfiles.Add(profile);
            var otherProfile = new TunnelServerProfile { Id = Guid.NewGuid(), Name = profile.Name,
                UserId = admin.SubjectId.ToString("D"), Revision = 1 };
            db.TunnelServerProfiles.Add(otherProfile);
            await db.SaveChangesAsync();
            if (await store.BindingAsync(user, target, default) != null) throw new Exception("Draft auto-bound");
            foreach (var bad in new[] { intent with { ProfileId = otherProfile.Id }, intent with { ProfileRevision = 2 },
                intent with { InstanceRef = new('1', 64) }, intent with { Revision = new('2', 64) } })
                if (await store.BindAsync(user, target, bad, observer, Manage, default) != null) throw new Exception("Stale bind");
            var checks = 0;
            if (await store.BindAsync(user, target, intent, observer, _ => Task.FromResult(++checks == 1), default) != null ||
                await store.BindingAsync(user, target, default) != null) throw new Exception("Late revocation ignored");
            binding = await store.BindAsync(user, target, intent, observer, Manage, default) ?? throw new Exception("Bind failed");
        }

        await using (var db = Open())
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=OFF");
            var store = new FrpcAccessStore(db, clock);
            var fresh = user with { SessionId = Guid.NewGuid() };
            if ((await store.BindingAsync(fresh, target, default))?.Id != binding ||
                await observer.ReadAsync(fresh, target, store.AuthorizeAsync, intent.InstanceRef, default) != null ||
                await store.UnbindAsync(admin, target, binding, Manage, default))
                throw new Exception("Binding persistence or session isolation failed");
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER reject_audit BEFORE INSERT ON tunnel_audit_entries
                BEGIN SELECT RAISE(ABORT, 'audit unavailable'); END;
                """);
            try
            {
                await store.UnbindAsync(user, target, binding, Manage, default);
                throw new Exception("Unaudited unlink");
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 19) { }
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_audit");
            if ((await store.BindingAsync(user, target, default))?.Id != binding ||
                !await store.UnbindAsync(user, target, binding, Manage, default) ||
                !await db.TunnelServerProfiles.AnyAsync(p => p.Id == profile.Id)) throw new Exception("Unlink damaged draft");
            async Task<Guid?> Race()
            {
                await using var connection = Open();
                return await new FrpcAccessStore(connection, clock).BindAsync(user, target, intent, observer, Manage, default);
            }
            var results = await Task.WhenAll(Task.Run(Race), Task.Run(Race));
            if (results.Count(x => x != null) != 1) throw new Exception("Binding collision");
            if (!await store.RevokeAsync(admin, user, target, generation, Revoke, default) ||
                await store.BindingAsync(user, target, default) != null) throw new Exception("Revocation failed");
            if (await store.AssignAsync(admin, assignment, Allow, default) != null)
                throw new Exception("Revoked request replayed");
            var next = await store.AssignAsync(admin, assignment with { RequestId = Guid.NewGuid() }, Allow, default);
            if (next == null || next == generation || await store.BindingAsync(user, target, default) != null ||
                await store.RevokeAsync(admin, user, target, generation, Revoke, default) ||
                await store.BindAsync(user, target, intent, observer, Manage, default) != null)
                throw new Exception("Old authority replayed");
            var current = await observer.ReadAsync(user, target, store.AuthorizeAsync, null, default);
            if (current == null || await store.BindAsync(user, target, intent with
                { InstanceRef = current.Instance.InstanceRef, Revision = current.Instance.Revision }, observer, Manage, default) == null)
                throw new Exception("Fresh bind failed");
            await db.TunnelServerProfiles.Where(p => p.Id == profile.Id).ExecuteDeleteAsync();
            db.TunnelServerProfiles.Add(profile);
            await db.SaveChangesAsync();
            if (await store.BindingAsync(user, target, default) != null ||
                await store.AuthorizeAsync(user, target, default) == null) throw new Exception("Draft deletion changed grant");
            clock.Now = clock.Now.AddHours(2);
            if (await store.AuthorizeAsync(user, target, default) != null ||
                await store.AssignAsync(admin, assignment with { Expires = clock.Now.AddHours(1) }, Allow, default) == null)
                throw new Exception("Grant expiry failed");
            if (await db.TunnelAuditEntries.CountAsync(x => x.Action == "frpc.bind") != 3 ||
                await db.TunnelAuditEntries.CountAsync(x => x.Action == "frpc.unbind") != 1)
                throw new Exception("Incorrect binding audit trail");
        }

        await using var clean = Open("new-core.db");
        await clean.Database.EnsureCreatedAsync();
        var rebuilt = new FrpcAccessStore(clean, clock);
        await rebuilt.ProvisionAsync(default);
        if (await rebuilt.AuthorizeAsync(user, target, default) != null ||
            await rebuilt.AssignAsync(admin, assignment with { Expires = clock.Now.AddHours(1) }, Allow, default) == null ||
            await observer.ReadAsync(user, target, rebuilt.AuthorizeAsync, null, default) == null ||
            await rebuilt.BindingAsync(user, target, default) != null) throw new Exception("New Core recovery failed");
        Console.WriteLine("PASS frpc SQLite grants, restart, binding race, revocation, audit rollback and explicit reauthorization.");
    }
}
