using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.WebServers;

internal static class NativeSiteHandoffChecks
{
    internal static int Run(string address, string scenario, ISystemLanguage language)
    {
        var task = RunAsync(address, scenario, language);
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        return task.GetAwaiter().GetResult();
    }

    private static async Task<int> RunAsync(string address, string scenario, ISystemLanguage language)
    {
        string phase = "setup";
        try
        {
            var guarded = scenario == "--windows-firewall-write-handoff";
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(guarded ? 7 : 3));
            var ct = timeout.Token;
            var uri = new Uri(address);
            if (guarded || scenario == "--windows-firewall-live-handoff")
            {
                phase = "Windows firewall TLS handoff";
                return await FirewallHandoffChecks.WindowsAsync(uri, guarded, ct);
            }
            var dockerAlert = scenario is "--docker-alert-handoff" or "--docker-ping-handoff" or "--docker-container-handoff" or "--docker-image-handoff" or "--docker-target-network-handoff" or "--docker-volume-handoff";
            var frpcAlert = scenario == "--frpc-alert-handoff";
            var pinnedAlert = (dockerAlert || frpcAlert) && uri.Scheme == "https";
            if (frpcAlert && !pinnedAlert) return 64;
            if ((!pinnedAlert && uri.Scheme != "http") || uri.Host != "127.0.0.1" || uri.Port < 1024 ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.PathAndQuery != "/"
                || !Console.IsInputRedirected) return 64;
            if (scenario is "--bookmark-uninstall-handoff" or "--proxy-uninstall-handoff" or "--tunnel-uninstall-handoff" or "--backup-uninstall-handoff")
                return await RecordUninstallHandoffChecks.RunAsync(address, scenario, language, ct);
            if (scenario == "--linux-proxy-uninstall-handoff")
            {
                phase = "Linux proxy uninstall";
                return await RecordUninstallHandoffChecks.LinuxProxyAsync(address, language, ct);
            }
            if (scenario == "--linux-bookmark-uninstall-handoff")
            {
                phase = "Linux account bookmark uninstall";
                return await RecordUninstallHandoffChecks.LinuxBrowserAsync(address, language, ct, history: false);
            }
            if (scenario is "--linux-deployment-uninstall-handoff" or "--linux-retained-volume")
            {
                phase = "Linux retained deployment uninstall";
                return await RecordUninstallHandoffChecks.LinuxDeploymentAsync(address, language, ct, scenario == "--linux-retained-volume");
            }
            if (scenario == "--remote-backup-uninstall-handoff")
            {
                phase = "Remote definition backup uninstall";
                return await RecordUninstallHandoffChecks.RemoteBackupAsync(address, language, ct);
            }
            if (scenario == "--compose-uninstall-handoff")
            {
                phase = "Compose source uninstall";
                return await ComposeUninstallLiveChecks.RunAsync(address, language, ct);
            }
            var secret = await Console.In.ReadLineAsync(ct);
            if (secret is not { Length: 64 } || !secret.All(char.IsAsciiHexDigitLower)) return 64;
            var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            if (pinnedAlert)
            {
                var pin = await Console.In.ReadLineAsync(ct);
                if (pin is not { Length: 64 } || !pin.All(char.IsAsciiHexDigitUpper))
                {
                    handler.Dispose();
                    return 64;
                }
                handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert?.GetCertHashString(HashAlgorithmName.SHA256) == pin;
            }
            using var http = new HttpClient(handler);
            var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
            phase = "login";
            var gitBuild = scenario == "--git-build-live";
            var database = scenario == "--database-live";
            var docker = dockerAlert || scenario == "--docker-live-resolution";
            var subscription = scenario is "--subscription-live-handoff" or "--profile-live-handoff";
            var smb = scenario is "--smb-live-handoff" or "--smb-removal-live-handoff";
            var firewall = scenario is "--firewall-live-handoff" or "--firewall-incoming-live-handoff" or "--firewall-outgoing-live-handoff" or "--firewall-incoming-reject-live-handoff" or "--firewall-outgoing-reject-live-handoff";
            var squid = scenario == "--squid-live-handoff";
            var proxy = scenario == "--proxy-live-handoff";
            var tunnels = frpcAlert || scenario == "--tunnels-live-handoff";
            var publication = scenario == "--nginx-live-publication";
            await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
                new("rktest", secret, ClientPlatformKind.Windows, gitBuild ? "git-desktop" : database ? "database-desktop" : docker ? "docker-desktop" : subscription ? "subscription-desktop" : smb ? "smb-desktop" : firewall ? "firewall-desktop" : squid ? "squid-desktop" : proxy ? "proxy-desktop" : tunnels ? "tunnels-desktop" : "nginx-desktop", "1.0"), false, false, ct);
            if (gitBuild)
            {
                phase = "Git desktop credential and history";
                return await GitBuildLiveChecks.RunAsync(http, session, ct);
            }
            if (database)
            {
                phase = "database observation";
                return await DatabaseLiveChecks.RunAsync(http, session, language, ct);
            }
            if (dockerAlert || frpcAlert)
            {
                var probe = scenario switch
                {
                    "--frpc-alert-handoff" => "frpc",
                    "--docker-ping-handoff" => "ping",
                    "--docker-container-handoff" => "container_inspect",
                    "--docker-image-handoff" => "image_inspect",
                    "--docker-target-network-handoff" => "target_network_inspect",
                    "--docker-volume-handoff" => "volume_inspect",
                    "--docker-alert-handoff" => "network_inspect",
                    _ => throw new ArgumentException(nameof(scenario))
                };
                phase = $"{probe} alert";
                var type = frpcAlert ? "tunnel.disconnected" : $"docker.{probe}_timeout";
                var recovery = frpcAlert ? "tunnel.reconnected" : $"docker.{probe}_recovered";
                var alertMemory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"alerts-{Guid.NewGuid():N}.json"));
                var connection = alertMemory.Capture(session);
                var alerts = new RemoteEventAlertClient(http, session);
                var initialPage = await alerts.ListAlertsAsync(connection, ct);
                var open = initialPage.Items.Single(row => row.Type == type);
                if (open.Status != OperationalAlertStatus.Open || open.OccurrenceCount != 1 || open.AcknowledgedAt != null ||
                    open.ProblemCode != type || initialPage.Summary.OpenCount != 1) return 81;
                Console.WriteLine($"verified {open.AlertId:D}");
                Console.Out.Flush();
                if (await Console.In.ReadLineAsync(ct) != "refresh") return 82;
                var refreshed = await alerts.ListAlertsAsync(connection, ct);
                var resolved = refreshed.Items.Single(row => row.Type == type);
                if (resolved.AlertId != open.AlertId || resolved.LastEventId == open.LastEventId ||
                    resolved.OccurrenceCount != 1 || resolved.Status != OperationalAlertStatus.Resolved ||
                    resolved.AcknowledgedAt == null || resolved.ProblemCode != recovery ||
                    refreshed.Summary is not { OpenCount: 0, AcknowledgedCount: 0 }) return 83;
                Console.WriteLine($"PASS desktop observed Android acknowledgement and Core recovery {open.AlertId:D}");
                return 0;
            }
            if (docker)
            {
                phase = "docker resolution";
                return await DockerResolutionLiveChecks.RunAsync(http, session, language, ct);
            }
            if (subscription)
            {
                if (scenario == "--profile-live-handoff")
                {
                    phase = "profile handoff";
                    return await ProfileHandoffChecks.RunAsync(http, session, ct);
                }
                phase = "subscription handoff";
                return await SubscriptionHandoffChecks.RunAsync(http, session, ct);
            }
            if (smb)
            {
                phase = "smb handoff";
                return await SmbHandoffChecks.RunAsync(session, secret, scenario == "--smb-removal-live-handoff", ct);
            }
            if (firewall)
            {
                phase = "firewall handoff";
                return scenario == "--firewall-live-handoff"
                    ? await FirewallHandoffChecks.RunAsync(http, session, ct)
                    : await FirewallHandoffChecks.DefaultsAsync(http, session,
                        scenario.StartsWith("--firewall-incoming-", StringComparison.Ordinal),
                        scenario.EndsWith("-reject-live-handoff", StringComparison.Ordinal), ct);
            }
            if (squid)
            {
                phase = "squid handoff";
                return await SquidHandoffChecks.RunAsync(http, session, ct);
            }
            if (proxy)
            {
                phase = "proxy handoff";
                return await ProxyServerHandoffChecks.RunAsync(http, session, ct);
            }
            if (tunnels)
            {
                phase = "tunnel handoff";
                return await TunnelHandoffChecks.RunAsync(http, session, ct);
            }
            var app = new AppId("relaxkonos.webservers");
            var permissions = new CertificateCapabilityChecks.Permission(app.Value);
            permissions.Granted.Add(AppPermissions.ServerWebServersRead);
            permissions.Granted.Add(AppPermissions.ServerWebServersManage);
            var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"nginx-{Guid.NewGuid():N}.json"));
            if (publication)
            {
                phase = "managed discovery";
                IServerWebServers managed = new ServerWebServersCapability(app, permissions, new ExternalServerConnection(memory.Capture(session)),
                    new RemoteWebServerClient(http, session), new HostElevationBroker(http, session, null!, memory));
                var server = (await managed.DiscoverAsync(ct)).Single().Id;
                var records = await managed.ListPublicationsAsync(server, ct);
                if (records is not { Revision: not null, PendingOperationId: null, Records.Count: 0 }) return 72;
                phase = "managed preview";
                var definition = new UpsertWebServerSiteRequest("handoff", "Handoff", [new("handoff.example.test", 18085)], "/var/www/site");
                var create = new NginxPublicationIntent(records.Revision, definition, null, null);
                var review = await managed.PreviewPublicationAsync(server, create, ct);
                if (review == null || review.OperationId == Guid.Empty || review.SiteId != definition.Id ||
                    review.Withdraw || review.GrantReadAccess || review.ExpectedRevision != records.Revision) return 73;
                phase = "managed commit";
                var published = await managed.CommitPublicationAsync(server, new(create, review, true), ct);
                if (published is not { Record: { } saved, Withdrawn: false } || published.OperationId != review.OperationId ||
                    saved.Id != definition.Id || saved.ServerId != server) return 74;
                phase = "managed receipt";
                var expected = new NginxPublicationReceipt(review.OperationId, "committed", false, saved.UpdatedAt);
                if (await managed.GetPublicationReceiptAsync(server, review.OperationId, ct) != expected) return 75;
                Console.WriteLine($"verified {review.OperationId:D}");
                Console.Out.Flush();
                phase = "wait for managed withdrawal";
                if (!Guid.TryParseExact(await Console.In.ReadLineAsync(ct), "D", out var removed) || removed == review.OperationId) return 76;
                phase = "managed observer";
                var after = await managed.ListPublicationsAsync(server, ct);
                if (after is not { Revision: not null, PendingOperationId: null, Records.Count: 0 }
                    || await managed.GetPublicationReceiptAsync(server, review.OperationId, ct) != expected ||
                    await managed.GetPublicationReceiptAsync(server, removed, ct) != new NginxPublicationReceipt(removed, "committed", true, null))
                    return 77;
                try { await managed.PreviewPublicationAsync(server, create with { ExpectedRevision = after.Revision }, ct); return 78; }
                catch (WebServerApiException error) when (error.StatusCode == HttpStatusCode.Forbidden) { }
                await session.LogoutAsync(ct);
                try { await managed.GetPublicationReceiptAsync(server, removed, ct); return 79; }
                catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException) { }
                Console.WriteLine("PASS desktop observed Android withdrawal, both receipts, preview forbidden and logout invalidated access");
                return 0;
            }
            var api = new NativeWebSitesCapability(app, permissions, new ExternalServerConnection(memory.Capture(session)),
                http, new HostElevationBroker(http, session, null!, memory),
                DispatchProxy.Create<IServerFiles, NativeSitePickerFixture>(),
                DispatchProxy.Create<IExternalAppWindowHandle, NativeSitePickerFixture>());
            var bind = scenario switch
            {
                "--nginx-ula-handoff" => "[fd87:3::1]",
                "--nginx-private-handoff" => "10.87.3.1",
                "--nginx-live-handoff" => "127.0.0.1",
                _ => throw new InvalidOperationException()
            };
            var joint = bind != "127.0.0.1";
            const string originalName = "original.example.test", movedName = "changed.example.test";
            async Task<(string, SiteChangeIntent, SiteChangeIntent?)> Observe(int current, string? slot)
            {
                var service = (await api.ListInstancesAsync(ct)).Items.Single();
                var graph = await api.ListSitesAsync(service.InstanceRef, ct);
                var row = graph.Items.Single(s => s.Names.Single().Value == (joint && current == 18085 ? movedName : originalName));
                var listener = row.Listeners.Single();
                if (service.ProcessState != WebServerProcessState.Running || graph.Summary.Outcome != ObservationOutcome.Complete
                    || !row.ExplicitTls || listener.Value != $"{bind}:{current}") throw new InvalidDataException();
                if (row.Certificate?.Value != slot) throw new InvalidDataException();
                var controller = slot != null;
                foreach (var action in new[] { "previewName", "previewPort", "previewCertificate" })
                    if (row.Actions.Any(a => a.Action == action && a.Availability == ActionAvailability.Allowed) != controller)
                        throw new InvalidOperationException("Unexpected preview authority.");
                if (joint && row.Actions.Any(a => a.Action == "previewNamePort" && a.Availability == ActionAvailability.Allowed) != controller)
                    throw new InvalidOperationException("Unexpected joint preview authority.");
                var portChange = new SiteFieldPatch(listener.FieldRef, SiteFieldKind.ListenPort, Port: current == 18084 ? 18085 : 18084);
                return (service.InstanceRef, new(SiteChangeKind.Update, graph.Revision, row.SiteRef,
                    Changes: joint ? [new(row.Names.Single().FieldRef, SiteFieldKind.ServerName,
                        Name: current == 18084 ? movedName : originalName), portChange] : [portChange]),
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
            if (!preview.RequiresReload || preview.Differences.Count != (joint ? 2 : 1)
                || joint && preview.Differences[0] is not { Field: "ServerName", Before: originalName, After: movedName, Redacted: false }
                || preview.Differences[^1] is not { Field: "ListenPort", Redacted: false } change
                || change.Before != $"{bind}:18084" || change.After != $"{bind}:18085")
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
            if (await Console.In.ReadLineAsync(ct) != (joint ? "takeover" : "handoff")) return 65;
            phase = "observe after handoff";
            var (next, update, _) = await Observe(joint ? 18085 : 18084, null);
            if (joint && (next != prior || update.ExpectedRevision != priorIntent.ExpectedRevision)) return 72;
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
            if (joint)
            {
                if (priorReview.ExpiresAtUtc <= DateTimeOffset.UtcNow || priorCertificate.ExpiresAtUtc <= DateTimeOffset.UtcNow) return 73;
                Console.WriteLine("revoked");
                Console.Out.Flush();
                if (await Console.In.ReadLineAsync(ct) != "handoff") return 74;
                phase = "read restored binding";
                await Observe(18084, null);
                if (await api.GetSiteChangeAsync(id, ct) != result || await api.GetSiteChangeAsync(certificateId, ct) != proof)
                    throw new InvalidDataException();
            }
            phase = "logout";
            await session.LogoutAsync(ct);
            try { await api.ListInstancesAsync(ct); return 67; }
            catch (UnauthorizedAccessException) { }
            if (joint)
                Console.WriteLine($"PASS desktop observed {bind}, restored host and port, both receipts, unexpired joint and certificate reviews denied on unchanged revision, logout invalidated access");
            else Console.WriteLine("PASS desktop observed restored port, no certificate grant or edit actions, both old reviews and fresh preview forbidden after handoff, logout invalidated capability");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Failed at {phase} ({error.GetType().Name})");
            return 1;
        }
    }
}
