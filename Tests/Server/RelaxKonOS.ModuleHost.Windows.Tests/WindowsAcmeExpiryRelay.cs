using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

// Keep the real Pebble orders and challenges, but omit the optional ARI endpoint
// so both issuances exercise the configured one-day expiry window.
internal static class WindowsAcmeExpiryRelay
{
    internal static async Task<WebApplication> StartAsync(CancellationToken ct)
    {
        using var pem = X509Certificate2.CreateFromPemFile("server.pem", "server.key");
        // Schannel needs a key container for the server credential.
        var tls = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 14000, o => o.UseHttps(tls)));
        var relay = builder.Build();
        var client = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ServerCertificateCustomValidationCallback = (_, peer, _, errors) =>
                errors is SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateChainErrors &&
                peer != null && peer.RawData.AsSpan().SequenceEqual(tls.RawData)
        }) { Timeout = TimeSpan.FromSeconds(15) };
        relay.Lifetime.ApplicationStopped.Register(client.Dispose);
        relay.Lifetime.ApplicationStopped.Register(tls.Dispose);
        relay.Use(async (context, next) =>
        {
            try
            {
                await next(context);
                Console.WriteLine($"PEBBLE {context.Request.Method} {context.Response.StatusCode}");
            }
            catch (Exception e)
            {
                Console.WriteLine($"PEBBLE {e.GetType().Name} {e.InnerException?.GetType().Name}");
                throw;
            }
        });
        relay.Run(async context =>
        {
            var input = context.Request;
            if (input.Host.Value != "127.0.0.1:14000" || input.Method is not ("GET" or "HEAD" or "POST"))
            {
                context.Response.StatusCode = 400;
                return;
            }
            using var request = new HttpRequestMessage(new HttpMethod(input.Method),
                "https://127.0.0.1:14002" + input.Path.ToUriComponent() + input.QueryString.ToUriComponent());
            request.Headers.Host = input.Host.Value;
            request.Headers.TryAddWithoutValidation("User-Agent", input.Headers.UserAgent.ToArray());
            if (input.Method == "POST")
            {
                request.Content = new StreamContent(input.Body);
                request.Content.Headers.ContentLength = input.ContentLength;
                request.Content.Headers.TryAddWithoutValidation("Content-Type", input.ContentType);
            }
            using var reply = await client.SendAsync(request, context.RequestAborted);
            context.Response.StatusCode = (int)reply.StatusCode;
            foreach (var name in new[] { "Replay-Nonce", "Location", "Link", "Retry-After" })
                if (reply.Headers.TryGetValues(name, out var values))
                    context.Response.Headers[name] = values.ToArray();
            context.Response.ContentType = reply.Content.Headers.ContentType?.ToString();
            if (input.Method == "HEAD") return;
            if (input.Path == "/dir" && reply.IsSuccessStatusCode)
            {
                var directory = JsonNode.Parse(await reply.Content.ReadAsStringAsync(context.RequestAborted))!.AsObject();
                directory.Remove("renewalInfo");
                await context.Response.WriteAsync(directory.ToJsonString(), context.RequestAborted);
                return;
            }
            await reply.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        });
        await relay.StartAsync(ct);
        return relay;
    }
}
