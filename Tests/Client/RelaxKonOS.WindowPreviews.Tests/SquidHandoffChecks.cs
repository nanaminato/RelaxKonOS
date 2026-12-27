using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.GatewayProxy;

internal static class SquidHandoffChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.squid");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerSquidRead);
        permissions.Granted.Add(AppPermissions.ServerSquidManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"squid-{Guid.NewGuid():N}.json"));
        IServerSquidObservation sdk = new ServerSquidObservationCapability(app, permissions,
            new ExternalServerConnection(memory.Capture(session)), http, ct);
        static int? Port(SquidWorkspaceObservation view) =>
            view.Configuration?.Directives.Items.Single(i => i.Value.Kind == SquidDirectiveKind.Listener).Value.Port;
        var initial = await sdk.ObserveAsync(ct);
        if (Port(initial) != 12345 || !sdk.CanPreview(initial)) return 101;
        var review = await sdk.PreviewAsync(initial, 18085, ct);
        var report = await sdk.ValidateAsync(review, ct);
        var submitted = await sdk.PublishAsync(new(report, true), ct);
        if (submitted.Result.Outcome != SquidPublishOutcome.Verified ||
            await sdk.ReceiptAsync(submitted.OperationId, ct) != submitted) return 102;
        var changed = await sdk.ObserveAsync(ct);
        if (Port(changed) != 18085) return 103;
        var stale = await sdk.ValidateAsync(await sdk.PreviewAsync(changed, 18086, ct), ct);
        Console.WriteLine($"verified {submitted.OperationId:D}");
        Console.Out.Flush();
        if (await Console.In.ReadLineAsync(ct) != "handoff") return 104;
        try { await sdk.PublishAsync(new(stale, true), ct); return 105; }
        catch (UnauthorizedAccessException) { }
        var observed = await sdk.ObserveAsync(ct);
        if (Port(observed) != 18084 || sdk.CanPreview(observed)) return 106;
        try { await sdk.ReceiptAsync(submitted.OperationId, ct); return 107; }
        catch (UnauthorizedAccessException) { }
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed Android listener, lost pending publication, preview and receipt access");
        return 0;
    }
}
