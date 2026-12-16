using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Tunnels;

internal sealed class FrpcPublicationChecks : IFrpcObservationSource
{
    private const string Original = "serverAddr = \"edge.example.test\"\nserverPort = 7000\n[auth]\nmethod = \"token\"\ntoken = \"old-private\"\n";
    private string config = Original;
    private int reads;
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public Task<FrpcSample?> SampleAsync(FrpcTarget target, CancellationToken ct)
    {
        reads++;
        return Task.FromResult<FrpcSample?>(new(target.Owner, target.Service, "launch", 100, 10, "executable",
            "file", new('A', 64), "/active", ["-c", "/active"], true, true));
    }
    public Task<FrpcConfiguration?> ProjectAsync(FrpcSample expected, ReadOnlyMemory<byte> key, CancellationToken ct) =>
        Task.FromResult(FrpcConfigurationReader.Read(Encoding.UTF8.GetBytes(config.ReplaceLineEndings()), key.Span));

    internal static async Task RunAsync(string root)
    {
        await using var db = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        var clock = new Clock();
        var store = new FrpcAccessStore(db, clock);
        await store.ProvisionAsync(default);
        var secrets = new DataProtectionSecretStore(db, new EphemeralDataProtectionProvider());
        using var module = new CollectibleTunnelExecution();
        var source = new FrpcPublicationChecks();
        var observer = new FrpcObserver(source);
        var actor = new ObservationScope("host", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "tunnels", ObservationPolicy.Tunnels, null);
        var target = new FrpcTarget(FrpcOwner.ServerChild, Guid.NewGuid().ToString("N"));
        var assignment = new FrpcAssignment(actor, target, FrpcAccess.Read | FrpcAccess.Bind | FrpcAccess.Publish,
            clock.Now.AddHours(1));
        var grant = await store.AssignAsync(actor, assignment, (_, _, _) => Task.FromResult(true), default)
            ?? throw new Exception("Missing grant");
        var profile = new TunnelServerProfile { Id = Guid.NewGuid(), UserId = actor.SubjectId.ToString("D"),
            Revision = 1, Name = "edge", Host = "edge.example.test", AuthKind = TunnelAuthKind.Token,
            RuntimeMode = TunnelRuntimeMode.External, ExternalExecutablePath = Path.GetFullPath(Path.Combine(root, "frpc")) };
        var proxy = new TunnelDefinition { Id = Guid.NewGuid(), UserId = profile.UserId, ServerProfileId = profile.Id,
            Name = "api", Protocol = TunnelProtocol.Tcp, LocalPort = 80, RemotePort = 8080, Revision = 1, Enabled = true };
        db.TunnelServerProfiles.Add(profile);
        db.TunnelDefinitions.Add(proxy);
        await db.SaveChangesAsync();
        Task<bool> Allow(CancellationToken _) => Task.FromResult(true);
        var item = (await observer.InventoryAsync(store, actor, true, () => Task.FromResult(true), default)).Items.Single();
        var binding = await store.BindAsync(actor, target, new(profile.Id, 1, item.InstanceRef[64..], item.Revision),
            observer, Allow, default) ?? throw new Exception("No test binding");
        var intent = new FrpcPublishIntent(item.InstanceRef, item.Revision, binding, 1);
        Task<FrpcPublishReview?> Preview() => store.PreviewPublishAsync(actor, intent, observer, secrets, module.Module, Allow, default);
        Task<FrpcPublishInput?> Prepare(FrpcPublishReview expected) =>
            store.PreparePublishAsync(actor, intent, expected, observer, secrets, module.Module, Allow, default);
        if (await Preview() != null) throw new Exception("Native token reused");
        const string token = "fixture-private-secret";
        await secrets.SetProfileTokenAsync(profile.Id, token, default);
        var review = await Preview() ?? throw new Exception("No publish review");
        var wire = JsonSerializer.Serialize(review);
        if (wire.Contains(token) || wire.Contains("old-private") || wire.Contains(profile.Host) ||
            review.PreviousCount != 0 || review.DesiredCount != 1) throw new Exception("Unsafe review");
        var prepared = await Prepare(review) ?? throw new Exception("Missing frozen candidate");
        var bytes = prepared.Content;
        if (!Encoding.UTF8.GetString(bytes.Span).Contains(token)) throw new Exception("Missing secret in candidate");
        prepared.Dispose();
        if (bytes.Span.ContainsAnyExcept((byte)0)) throw new Exception("Candidate retained");

        foreach (var bad in new[] { review with { OperationId = Guid.NewGuid() }, review with { DesiredCount = 3 },
            review with { Proof = new('F', 64) }, review with { ExpiresAt = review.ExpiresAt.AddSeconds(-1) } })
            if (await Prepare(bad) != null) throw new Exception("Altered proof accepted");
        proxy.LocalPort++;
        await db.SaveChangesAsync();
        if (await Prepare(review) != null) throw new Exception("Silent draft drift");
        proxy.LocalPort--;
        await db.SaveChangesAsync();
        await secrets.SetProfileTokenAsync(profile.Id, token, default);
        if (await Prepare(review) != null) throw new Exception("Secret generation replayed");
        if (await Preview() == null) throw new Exception("New secret rejected");
        var auditCount = await db.TunnelAuditEntries.CountAsync(x => x.Action == "frpc.preview");
        var checks = 0;
        if (await store.PreviewPublishAsync(actor, intent, observer, secrets, module.Module,
                _ => Task.FromResult(++checks < 3), default) != null || checks != 3 ||
            await db.TunnelAuditEntries.CountAsync(x => x.Action == "frpc.preview") != auditCount)
            throw new Exception("Late withdrawal recorded a successful review");
        var wrongKey = new DataProtectionSecretStore(db, new EphemeralDataProtectionProvider());
        if (await store.PreviewPublishAsync(actor, intent, observer, wrongKey, module.Module, Allow, default) != null)
            throw new Exception("Lost data protection key ignored");
        foreach (var unsupported in new[] { Original + "# preserve\n", Original + "includes = []\n",
            Original.Replace("edge.", "different."), Original.Replace("7000", "7001") })
        {
            source.config = unsupported;
            if (await Preview() != null) throw new Exception("Lossy or redirected publication accepted");
        }
        source.config = Original;
        profile.AuthKind = TunnelAuthKind.None;
        await db.SaveChangesAsync();
        await secrets.DeleteProfileSecretsAsync(profile.Id, default);
        if (await Preview() != null) throw new Exception("Native authentication stripped");
        profile.AuthKind = TunnelAuthKind.Token;
        await db.SaveChangesAsync();
        await secrets.SetProfileTokenAsync(profile.Id, token, default);
        var fresh = await Preview() ?? throw new Exception("Fresh review failed");
        clock.Now = fresh.ExpiresAt;
        var count = source.reads;
        if (await Prepare(fresh) != null || source.reads != count) throw new Exception("Expired review reached native layer");
        await store.RevokeAsync(actor, actor, target, grant, (_, _, _, _) => Task.FromResult(true), default);
        if (await Preview() != null || source.reads != count) throw new Exception("Revoked publication reached native layer");
        var readOnly = assignment with { Access = FrpcAccess.Read | FrpcAccess.Bind };
        if (await store.AssignAsync(actor, readOnly, (_, _, _) => Task.FromResult(true), default) == null)
            throw new Exception("Missing read grant");
        item = (await observer.InventoryAsync(store, actor, true, () => Task.FromResult(true), default)).Items.Single();
        binding = await store.BindAsync(actor, target, new(profile.Id, 1, item.InstanceRef[64..], item.Revision),
            observer, Allow, default) ?? throw new Exception("Missing read-only link");
        intent = new(item.InstanceRef, item.Revision, binding, 1);
        count = source.reads;
        if (await Preview() != null || source.reads != count) throw new Exception("Bind permission enabled publication");
        Console.WriteLine("PASS frpc publication inputs, missing keys, ciphertext rotation, review tampering, layout and revocation.");
    }
}
