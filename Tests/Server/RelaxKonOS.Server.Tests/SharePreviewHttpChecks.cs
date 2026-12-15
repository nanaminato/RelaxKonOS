using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;

internal static class SharePreviewHttpChecks
{
    private sealed class Source : ISambaSource
    {
        public SambaInput? Read(SambaInput? parent, string path, int remainingBytes, CancellationToken ct) =>
            new("fixture", "v1", "[team]\npath=/private/fixture\ncomment=initial\nread only=yes\n"u8.ToArray());
        public bool Unchanged(SambaInput file, CancellationToken ct) => true;
    }

    private sealed class LocalHelper : IPrivilegedOperationTransport
    {
        private readonly SambaSourceGraph _graph = SambaSourceGraph.Read(new Source(), "fixture", default);
        private readonly SambaServiceEntry _entry = new("/etc/samba/smb.conf", 12, "generation", "fixture");
        internal int Reads;
        internal int Previews;

        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            object response;
            if (request.Operation == PrivilegedOperationKind.SmbObserveLinuxShares)
            {
                Reads++;
                response = SambaNativeObservation.Project(_graph, cancellationToken, _entry);
            }
            else if (request.Operation == PrivilegedOperationKind.SmbPreviewLinuxPatch && request.SmbLinuxPatch is { } patch)
            {
                Previews++;
                response = SambaNativeObservation.Preview(_graph, _entry, patch, cancellationToken);
            }
            else throw new Exception("Unexpected operation during a read-only preview.");
            return Task.FromResult(new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(response))));
        }
    }

    internal static async Task RunAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy("FileServicesRead", p => p.RequireRole("reader", "manager"));
            o.AddPolicy("FileServicesManage", p => p.RequireRole("manager"));
        });
        FileServicesLiveChecks.RegisterShareSession(builder.Services);
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton<IFileServiceAudit>(_ => throw new Exception("Preview requested mutation audit."));
        builder.Services.AddSingleton<IHostElevationSessionStore>(_ => throw new Exception("Preview requested elevation."));
        var helper = new LocalHelper();
        var provider = new LinuxSambaFileServiceProvider(new LinuxSambaPlatformAdapter(new PrivilegedSmbOperations(helper)));
        builder.Services.AddSingleton<IPrivilegedSmbOperations>(new PrivilegedSmbOperations(helper));
        builder.Services.AddSingleton<IFileServiceManager>(new FileServiceManager(new FixedResolver(provider)));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapFileServiceEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task<HttpResponseMessage> Preview(string role, string body)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, FileServiceApiRoutes.SharePreview)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            message.Headers.Add("X-Test-Role", role);
            return await client.SendAsync(message);
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, FileServiceApiRoutes.Shares);
        request.Headers.Add("X-Test-Role", "manager");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var observation = await response.Content.ReadFromJsonAsync<Observation<FileShareItem>>(RelaxKonOsJsonOptions.Default);
        var resource = observation!.Items.Single().Resource;
        var intent = new ShareChangeIntent(ShareChangeKind.Patch, resource.ResourceKey, resource.Revision, new("updated", false));
        var payload = JsonSerializer.Serialize(intent, RelaxKonOsJsonOptions.Default);
        using var denied = await Preview("reader", payload);
        using var duplicate = await Preview("manager", payload.Replace("\"readOnly\":false", "\"readOnly\":true,\"readOnly\":false"));
        using var path = await Preview("manager", payload.Replace("\"description\"", "\"path\""));
        TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && duplicate.StatusCode == HttpStatusCode.BadRequest &&
            path.StatusCode == HttpStatusCode.BadRequest && helper.Reads == 1 && helper.Previews == 0,
            "Invalid or unauthorized preview reached the native boundary.");
        using var accepted = await Preview("manager", payload);
        accepted.EnsureSuccessStatusCode();
        var json = await accepted.Content.ReadAsStringAsync();
        var review = JsonSerializer.Deserialize<ShareChangePreview>(json, RelaxKonOsJsonOptions.Default)!;
        TestAssert.Assert(review.Differences.Count == 2 && review.ReloadRequired == true && review.AccessMayChange &&
            review.Apply.Availability == ActionAvailability.Denied && review.Blockers.Contains("candidate_validation_required") &&
            !json.Contains("/private/fixture") && helper.Previews == 1 && helper.Reads == 3,
            "Preview did not verify the Linux patch or disclosed a private path.");
        await app.StopAsync();
        Console.WriteLine("PASS SMB loopback preview authorization, strict JSON and Linux candidate isolation.");
    }

    private sealed class FixedResolver(IFileServiceProvider provider) : IFileServiceProviderResolver
    {
        public IFileServiceProvider? Resolve(FileServiceProtocol protocol) => provider;
    }
}
