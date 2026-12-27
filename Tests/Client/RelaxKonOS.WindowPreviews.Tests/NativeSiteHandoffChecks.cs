using System.Net;
using System.Reflection;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.WebServers;

internal static class NativeSiteHandoffChecks
{
    internal static int Run(string address)
    {
        var task = RunAsync(address);
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        return task.GetAwaiter().GetResult();
    }

    private static async Task<int> RunAsync(string address)
    {
        string phase = "setup";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;
            var uri = new Uri(address);
            if (uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.Port < 1024 || uri.PathAndQuery != "/"
                || !Console.IsInputRedirected) return 64;
            var secret = await Console.In.ReadLineAsync(ct);
            if (secret is not { Length: 64 } || !secret.All(char.IsAsciiHexDigitLower)) return 64;
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
            var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
            phase = "login";
            await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
                new("rktest", secret, ClientPlatformKind.Windows, "nginx-desktop", "1.0"), false, false, ct);
            var app = new AppId("relaxkonos.webservers");
            var permissions = new CertificateCapabilityChecks.Permission(app.Value);
            permissions.Granted.Add(AppPermissions.ServerWebServersRead);
            permissions.Granted.Add(AppPermissions.ServerWebServersManage);
            var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"nginx-{Guid.NewGuid():N}.json"));
            var api = new NativeWebSitesCapability(app, permissions, new ExternalServerConnection(memory.Capture(session)),
                http, new HostElevationBroker(http, session, null!, memory),
                DispatchProxy.Create<IServerFiles, NativeSitePickerFixture>(),
                DispatchProxy.Create<IExternalAppWindowHandle, NativeSitePickerFixture>());
            async Task<(string, SiteChangeIntent, SiteChangeIntent?)> Observe(int current, string? slot)
            {
                var service = (await api.ListInstancesAsync(ct)).Items.Single();
                var graph = await api.ListSitesAsync(service.InstanceRef, ct);
                var row = graph.Items.Single(s => s.Names.Single().Value == "original.example.test");
                var listener = row.Listeners.Single();
                if (service.ProcessState != WebServerProcessState.Running || graph.Summary.Outcome != ObservationOutcome.Complete
                    || !row.ExplicitTls || listener.Value != $"127.0.0.1:{current}") throw new InvalidDataException();
                if (row.Certificate?.Value != slot) throw new InvalidDataException();
                var controller = slot != null;
                foreach (var action in new[] { "previewName", "previewPort", "previewCertificate" })
                    if (row.Actions.Any(a => a.Action == action && a.Availability == ActionAvailability.Allowed) != controller)
                        throw new InvalidOperationException("Unexpected preview authority.");
                return (service.InstanceRef, new(SiteChangeKind.Update, graph.Revision, row.SiteRef,
                    Changes: [new(listener.FieldRef, SiteFieldKind.ListenPort, Port: current == 18084 ? 18085 : 18084)]),
                    row.Certificate is { } certificate ? new SiteChangeIntent(SiteChangeKind.Update, graph.Revision, row.SiteRef,
                        Changes: [new(certificate.FieldRef, SiteFieldKind.Certificate,
                            CertificateSlot: slot == "primary" ? "alternate" : "primary")]) : null);
            }
            phase = "initial observation";
            var (initial, _, certificate) = await Observe(18084, "primary");
            phase = "certificate preview";
            var plan = await api.PreviewSiteChangeAsync(initial, certificate!, ct);
            if (!plan.RequiresReload || plan.Differences is not
                [{ Field: "Certificate", Before: "primary", After: "alternate", Redacted: false }])
                throw new InvalidDataException();
            phase = "certificate commit";
            var certificateId = Guid.NewGuid();
            var proof = await api.ApplySiteChangeAsync(initial, new(certificateId, plan.ReviewId, certificate!), ct);
            if (proof.Outcome != SiteChangeOutcome.Verified || await api.GetSiteChangeAsync(certificateId, ct) != proof)
                throw new InvalidDataException();
            var (instance, intent, _) = await Observe(18084, "alternate");
            phase = "preview";
            var preview = await api.PreviewSiteChangeAsync(instance, intent, ct);
            if (!preview.RequiresReload || preview.Differences is not
                [{ Field: "ListenPort", Before: "127.0.0.1:18084", After: "127.0.0.1:18085", Redacted: false }])
                throw new InvalidDataException();
            phase = "commit";
            var id = Guid.NewGuid();
            var result = await api.ApplySiteChangeAsync(instance, new(id, preview.ReviewId, intent), ct);
            if (result.Outcome != SiteChangeOutcome.Verified || await api.GetSiteChangeAsync(id, ct) != result)
                throw new InvalidDataException();
            phase = "prepare review before handoff";
            var (prior, priorIntent, restore) = await Observe(18085, "alternate");
            var priorCertificate = await api.PreviewSiteChangeAsync(prior, restore!, ct);
            var priorReview = await api.PreviewSiteChangeAsync(prior, priorIntent, ct);
            Console.WriteLine($"verified {id:D} {certificateId:D}");
            Console.Out.Flush();
            phase = "wait for controller handoff";
            if (await Console.In.ReadLineAsync(ct) != "handoff") return 65;
            phase = "observe after handoff";
            var (next, update, _) = await Observe(18084, null);
            if (await api.GetSiteChangeAsync(certificateId, ct) != proof) throw new InvalidDataException();
            if (await api.GetSiteChangeAsync(id, ct) != result) throw new InvalidDataException();
            phase = "pre-handoff approval";
            if (priorCertificate.ExpiresAtUtc <= DateTimeOffset.UtcNow) return 70;
            try
            {
                await api.ApplySiteChangeAsync(prior, new(Guid.NewGuid(), priorCertificate.ReviewId, restore!), ct);
                return 71;
            }
            catch (WebServerApiException error) when (error.StatusCode == HttpStatusCode.Forbidden) { }
            if (priorReview.ExpiresAtUtc <= DateTimeOffset.UtcNow) return 68;
            try
            {
                await api.ApplySiteChangeAsync(prior, new(Guid.NewGuid(), priorReview.ReviewId, priorIntent), ct);
                return 69;
            }
            catch (WebServerApiException error) when (error.StatusCode == HttpStatusCode.Forbidden) { }
            phase = "old controller preview";
            try { await api.PreviewSiteChangeAsync(next, update, ct); return 66; }
            catch (WebServerApiException error) when (error.StatusCode == HttpStatusCode.Forbidden) { }
            phase = "logout";
            await session.LogoutAsync(ct);
            try { await api.ListInstancesAsync(ct); return 67; }
            catch (UnauthorizedAccessException) { }
            Console.WriteLine("PASS desktop observed restored port, no certificate grant or edit actions, both old reviews and fresh preview forbidden after handoff, logout invalidated capability");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Failed at {phase} ({error.GetType().Name})");
            return 1;
        }
    }
}
