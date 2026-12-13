using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Settings;

internal static class WorkspaceEnvironmentTransportChecks
{
    public static async Task RunAsync()
    {
        var session = DispatchProxy.Create<IAuthSession, SessionProxy>();
        var stub = (SessionProxy)session;
        var calls = 0;
        var initial = new WorkspaceEnvironmentSnapshot(stub.Workspace.Id, "1", DateTimeOffset.UtcNow, [], EnvironmentPathMode.Append);
        var response = initial;
        using var http = new HttpClient(new ResponseHandler(request =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response, options: RelaxKonOsJsonOptions.Default) });
        }));
        var client = new WorkspaceEnvironmentClient(http, session);
        var target = client.CaptureConnection();
        await client.ReadAsync(target);
        if (calls != 1) throw new Exception("Workspace read was not dispatched once.");
        async Task RejectAsync(WorkspaceEnvironmentSnapshot invalid, bool save = false)
        {
            response = invalid;
            try
            {
                if (save) await client.SaveAsync(target, new("1", new([]), EnvironmentPathMode.Append));
                else await client.ReadAsync(target);
            }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid workspace environment snapshot was accepted.");
        }
        var item = new EnvironmentVariable("EXAMPLE", "value", null, EnvironmentValueKind.String, SettingsScope.Workspace, false, false, []);
        await RejectAsync(initial with { Variables = [item with { Source = SettingsScope.HostUser }] });
        await RejectAsync(initial with { Variables = [item with { Masked = true }] });
        await RejectAsync(initial with { Variables = [item, item with { Name = "example" }] });
        await RejectAsync(initial with { Revision = "-1" });
        await RejectAsync(initial, save: true);
        await RejectAsync(initial with { Revision = "3" }, save: true);
        await RejectAsync(initial with { Revision = "2", PathMode = EnvironmentPathMode.Replace }, save: true);
        response = initial with { Revision = "2", Variables = [item] };
        await client.SaveAsync(target, new("1", new([new("EXAMPLE", EnvironmentMutationKind.Set, "value")]), EnvironmentPathMode.Append));
        foreach (var mutation in new[] { new EnvironmentMutation("EXAMPLE", EnvironmentMutationKind.Delete),
            new EnvironmentMutation("EXAMPLE", EnvironmentMutationKind.Set, "different") })
        {
            try { await client.SaveAsync(target, new("1", new([mutation]), EnvironmentPathMode.Append)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Save accepted a receipt that did not reflect its mutation.");
        }
        stub.Session = stub.Session with { };
        if (client.IsCurrent(target)) throw new Exception("A replacement login retained the old workspace editor.");
        target = client.CaptureConnection();
        var before = calls;
        stub.OnAcquire = () => stub.Workspace = stub.Workspace with { Id = Guid.NewGuid() };
        try { await client.SaveAsync(target, new("1", new([]), EnvironmentPathMode.Replace)); }
        catch (RelaxKonOsAuthException error) when (error.Status == 409)
        {
            if (calls != before) throw new Exception("Workspace change during token acquisition dispatched a stale write.");
            Console.WriteLine("PASS: Workspace environment connection target is rechecked after token acquisition; stale writes are not sent.");
            return;
        }
        throw new Exception("Expected Workspace switch refusal.");
    }
}
