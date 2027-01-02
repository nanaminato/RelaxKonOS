using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.ApplicationDeployments;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Workspace;

internal static class DeploymentTransportChecks
{
    internal static async Task RunAsync()
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (WorkspaceLoginFixture)(object)auth;
        var wire = new Wire();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = wire });
        var client = new RemoteApplicationDeploymentClient(http, auth);
        var id = Guid.NewGuid();
        var plan = "uplan-" + Guid.NewGuid().ToString("N");
        var suffix = Guid.NewGuid().ToString("N") + "-" + new string('c', 64);
        async Task Denied(Func<Task> call)
        {
            try { await call(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Deployment request survived loss of authority.");
        }

        session.Role = DeviceRole.Observer;
        await Denied(() => client.ListDefinitionBackupsAsync(id));
        await Denied(() => client.ListRetainedVolumesAsync());
        await Denied(() => client.GetDefinitionBackupRemovalReceiptAsync(id, plan));
        await Denied(() => client.GetCatalogRemovalReceiptAsync(id, plan));
        await Denied(() => client.GetRetainedVolumeReceiptAsync(id, "data", plan));
        await Denied(() => client.RestoreDescriptorAsync(id, new([1], true), "test"));
        await Denied(() => client.RevokeDefinitionBackupUninstallAsync("bdf-" + suffix));
        await Denied(() => client.RevokeCatalogUninstallAsync("dpl-" + suffix));
        if (wire.Calls != 0) throw new Exception("Observer reached a management route.");
        wire.Response = HttpStatusCode.NotFound;
        if (await client.GetOperationAsync(id) != null) throw new Exception("Expected absent operation.");
        wire.OnSend = () => session.Address = "https://replacement.invalid";
        await Denied(() => client.GetSnapshotAsync(id));
        session.Address = session.ServiceId;
        wire.OnSend = null;
        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Role = DeviceRole.Observer;
        await Denied(() => client.RevokeCatalogUninstallAsync("dpl-" + suffix));
        if (wire.Calls != 2) throw new Exception("Unexpected deployment request after handoff.");
        Console.WriteLine("PASS deployment management reads, restore and revocations blocked for observer. Stale 404 discarded.");

        session.Role = DeviceRole.Controller;
        wire.Response = HttpStatusCode.Unauthorized;
        async Task RejectOnce(Func<Task> call)
        {
            var before = wire.Calls;
            try { await call(); throw new Exception("401 unexpectedly succeeded."); }
            catch (ApplicationDeploymentClientException e) when (e.StatusCode == 401) { }
            if (wire.Calls != before + 1) throw new Exception("Unkeyed mutation replayed.");
        }
        using var archive = new MemoryStream(new byte[200000]);
        await RejectOnce(() => client.UploadArchiveAsync("test.zip", archive));
        if (archive.Position != 0) throw new Exception("Rejected archive was buffered before transmission.");
        await RejectOnce(() => client.RevokeDefinitionBackupUninstallAsync("bdf-" + suffix));
        await RejectOnce(() => client.RevokeCatalogUninstallAsync("dpl-" + suffix));
        var data = new byte[] { 1, 2, 3 };
        var key = Guid.NewGuid().ToString("N");
        session.OnRefresh = () => data[0] = 9;
        try { await client.RestoreDescriptorAsync(id, new(data, true), key); throw new Exception("Unexpected restore."); }
        catch (ApplicationDeploymentClientException e) when (e.StatusCode == 401) { }
        if (data[0] != 9 || wire.Keyed.Count != 2 || wire.Keyed[0].Key != key || wire.Keyed[0] != wire.Keyed[1] ||
            !wire.Keyed[0].Body.Contains("AQID", StringComparison.Ordinal))
            throw new Exception("Restore did not preserve the original idempotency key and payload.");
        Console.WriteLine("PASS early 401 consumed zero archive bytes. Neither revoke replayed. Restore retained key and bytes.");

        wire.Copy = true;
        using var switching = new SwitchingStream(() => session.Role = DeviceRole.Observer);
        await Denied(() => client.UploadArchiveAsync("test.zip", switching));
        if (switching.Position == 0 || switching.Position >= switching.Length || wire.Body.Length >= 81920)
            throw new Exception("Archive payload leaked after control changed during a read.");
        Console.WriteLine("PASS control lost during first source read. No archive chunk transmitted.");
    }

    private sealed class SwitchingStream(Action change) : MemoryStream(new byte[200000])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var result = base.ReadAsync(buffer, cancellationToken);
            change();
            return result;
        }
    }

    private sealed class Wire : HttpMessageHandler
    {
        public int Calls;
        public HttpStatusCode Response;
        public Action? OnSend;
        public bool Copy;
        public readonly MemoryStream Body = new();
        public readonly List<(string Key, string Body)> Keyed = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            OnSend?.Invoke();
            if (request.Headers.TryGetValues("Idempotency-Key", out var values))
                Keyed.Add((values.Single(), await request.Content!.ReadAsStringAsync(ct)));
            if (Copy) await request.Content!.CopyToAsync(Body, ct);
            return new HttpResponseMessage(Response) { Content = JsonContent.Create(new { }) };
        }
    }
}
