using System.Net;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.App.WebServers;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Workspace;

internal static class NginxRetentionClientChecks
{
    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Wrong retained Nginx handoff.");
    }

    public static void Run()
    {
        var session = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        var auth = (SiteEditorSession)(object)session;
        auth.Platform = HostPlatformKind.Windows;
        using var server = new Handler();
        using var http = new HttpClient(server);
        var client = new RemoteWebServerClient(http, session);
        var authorization = new WebServerAuthorization(DispatchProxy.Create<IHostElevationBroker, SiteEditorElevation>());
        using var model = new WebServerManagerViewModel(client, null!, new WebServerWindowConnection(session),
            auth.Platform, new FirewallTestPermissions(), authorization, CurrentNginxChecks.Language);
        auth.Role = DeviceRole.Observer;
        model.LoadRetainedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(!model.ShowRetention && server.Requests == 0);
        auth.Role = DeviceRole.Controller;
        auth.Transport = "http://test.invalid";
        model.LoadRetainedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(server.Requests == 0);
        auth.Transport = auth.Service;
        model.LoadRetainedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(model.RetainedTrees.Single() == server.Target && model.RetainedTree == null);
        var tree = model.RetainedTree = model.RetainedTrees[0];
        int displays = 0, confirmations = 0;
        model.ShowRetentionGrantAsync = (grant, current) =>
        {
            Require(current() && grant.AuthorizationId == server.Grant && model.RetentionPlan == server.Original);
            displays++;
            return Task.CompletedTask;
        };
        model.ConfirmServiceActionAsync = (_, text) =>
        {
            Require(text.Contains(server.Original) && text.Contains(server.Target.Revision));
            confirmations++;
            return Task.FromResult(true);
        };
        void Request() => model.HandoffRetentionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        server.Changed = true;
        Request();
        Require(confirmations == 0 && server.Issued == 0);
        server.Changed = false;
        Request();
        Require(displays == 1 && confirmations == 1 && server.Revoked == 1 && !model.RetentionNotice.Contains(server.Grant));
        model.CheckRetentionReceiptCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(model.RetentionNotice.Contains(tree.Revision));
        server.Missing = true;
        model.CheckRetentionReceiptCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(!model.RetentionNotice.Contains(tree.Revision));
        Console.WriteLine("PASS Nginx desktop HTTPS controller, review drift, original receipt, missing receipt and grant revocation.");
        model.ConfirmServiceActionAsync = (_, _) => Task.FromResult(false);
        Request();
        Require(server.Issued == 1);
        model.ConfirmServiceActionAsync = (_, _) => Task.FromResult(true);
        server.OnIssue = () => model.RetainedTree = null;
        Request();
        Require(server.Issued == 2 && server.Revoked == 2 && displays == 1);
        model.RetainedTree = tree;
        model.ConfirmServiceActionAsync = (_, _) => { auth.ReplaceIdentity(); return Task.FromResult(true); };
        Request();
        Require(server.Issued == 2 && !model.ShowRetention && displays == 1);
        Console.WriteLine("PASS Nginx desktop cancellation, selection changed in flight and session invalidation.");
    }

    private sealed class Handler : HttpMessageHandler
    {
        public int Requests, Issued, Revoked;
        public bool Changed, Missing;
        public Action? OnIssue;
        public readonly NginxRetainedInventory Target = new(Guid.NewGuid(), new string('A', 64), 7, 2, 123,
            new("uplan-" + Guid.NewGuid().ToString("N"), new string('B', 64), true));
        public string Original => Target.Recovery!.OriginalPlanId;
        public string Grant => $"ngx-{Target.Id:N}-" + new string('c', 64);
        private NginxRetainedReview? _review;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            var options = RelaxKonOsJsonOptions.Default;
            Task<HttpResponseMessage> Ok(object body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, options)) });
            Require(request.Headers.Authorization?.Scheme == "Bearer");
            var path = request.RequestUri!.AbsolutePath;
            const string root = WebServerApiRoutes.RetainedInventory;
            if (request.Method == HttpMethod.Get && path == root) return Ok(new[] { Target });
            if (request.Method == HttpMethod.Get && path == root + "/uninstall/receipts/" + Original)
                return Missing ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
                    : Ok(new NginxRetainedRemovalReceipt(Original, Target.Id, Target.Revision));
            Require(request.Method == HttpMethod.Post);
            var route = root + "/" + Target.Id + "/uninstall/";
            if (path == route + "review")
            {
                _review = new("uplan-" + Guid.NewGuid().ToString("N"), Changed ? Target with { Bytes = 99 } : Target,
                    DateTimeOffset.UtcNow.AddMinutes(4).ToUnixTimeSeconds(), new string('C', 64));
                return Ok(_review);
            }
            var body = request.Content!.ReadAsStringAsync(token).GetAwaiter().GetResult();
            if (path == route + "authorize")
            {
                Require(JsonSerializer.Deserialize<AuthorizeNginxRetention>(body, options) == new AuthorizeNginxRetention(_review!, true));
                Issued++;
                OnIssue?.Invoke();
                return Ok(new NginxRetainedAuthorization(_review!.PlanId, Target.Id, Grant,
                    DateTimeOffset.FromUnixTimeSeconds(_review.ExpiresUnixSeconds)));
            }
            Require(path == root + "/uninstall/revoke" &&
                JsonSerializer.Deserialize<RevokeNginxRetention>(body, options)?.AuthorizationId == Grant);
            Revoked++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }
}
