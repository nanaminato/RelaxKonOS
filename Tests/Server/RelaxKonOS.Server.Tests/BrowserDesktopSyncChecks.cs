using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.IdentityModel.Tokens;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class BrowserDesktopSyncChecks
{
    internal static async Task RunAsync(string runner)
    {
        var root = Directory.CreateTempSubdirectory("rk-browser-sync-");
        var sessions = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var devices = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var control = 0;
        var peers = new List<Process>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct = timeout.Token;
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root.FullName });
            builder.Logging.ClearProviders();
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                foreach (var converter in RelaxKonOsJsonOptions.Default.Converters)
                    options.SerializerOptions.Converters.Add(converter);
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var users = new InMemoryUserRepository();
            var user = users.Add(new()
            {
                Id = Guid.NewGuid(), Username = "owner", PlatformIdentity = "fixture", Platform = HostPlatformKind.Windows
            });
            var workspaces = new InMemoryWorkspaceRepository();
            var workspace = Guid.NewGuid();
            workspaces.Add(new() { Id = workspace, UserId = user.Id });
            var path = Path.Combine(root.FullName, "operator.key");
            BusinessRecoveryKeyChecks.Create(path, RandomNumberGenerator.GetBytes(32));
            var config = builder.Configuration;
            config["BusinessRecovery:HostId"] = Guid.NewGuid().ToString();
            const string binding = "BusinessRecovery:Subjects:Windows:fixture:";
            config[binding + "Username"] = user.Username;
            config[binding + "SubjectId"] = Guid.NewGuid().ToString();
            config[binding + "KeyFile"] = path;
            builder.Services.AddSingleton<IUserRepository>(users);
            builder.Services.AddSingleton<IWorkspaceRepository>(workspaces);
            builder.Services.AddSingleton<IRegistryRepository, InMemoryRegistryRepository>();
            builder.Services.AddDbContext<RelaxKonOsDbContext>(o =>
                o.UseSqlite($"Data Source={Path.Combine(root.FullName, "browser.db")};Pooling=False"));
            builder.Services.AddScoped<IBrowserRepository, SqliteBrowserRepository>();
            var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
            builder.Services.AddAuthentication("Bearer").AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = false, ValidateAudience = false, ValidateIssuerSigningKey = true,
                    IssuerSigningKey = key, ValidateLifetime = true
                };
            });
            builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options,
                (principal, write) =>
                {
                    var index = Array.FindIndex(sessions, id => principal.FindFirstValue("sid") == id.ToString());
                    return index >= 0 && principal.FindFirstValue("sub") == user.Id.ToString() &&
                        principal.FindFirstValue("device_id") == devices[index].ToString() &&
                        principal.FindFirstValue("workspace_id") == workspace.ToString() &&
                        (!write || index == Volatile.Read(ref control));
                }));
            await using var app = builder.Build();
            using (var scope = app.Services.CreateScope())
                scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>().Database.EnsureCreated();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapBrowserEndpoints();
            await app.StartAsync(ct);
            async Task Expect(int i, string marker)
            {
                if (await peers[i].StandardOutput.ReadLineAsync(ct) == marker) return;
                await peers[i].WaitForExitAsync(ct);
                throw new InvalidOperationException($"Desktop {i} did not reach {marker}, exit {peers[i].ExitCode}.");
            }
            async Task Step(int i, string command, string marker)
            {
                await peers[i].StandardInput.WriteLineAsync(command);
                await Expect(i, marker);
            }
            for (var i = 0; i < 2; i++)
            {
                var peer = Process.Start(new ProcessStartInfo(Path.GetFullPath(runner))
                {
                    ArgumentList = { "--browser-sync-peer" }, UseShellExecute = false,
                    CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
                }) ?? throw new InvalidOperationException();
                peers.Add(peer);
                var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                    claims: [new Claim("sub", user.Id.ToString()), new Claim("role", "controller"),
                        new Claim("sid", sessions[i].ToString()), new Claim("device_id", devices[i].ToString()),
                        new Claim("workspace_id", workspace.ToString())], expires: DateTime.UtcNow.AddMinutes(3),
                    signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
                foreach (var value in new[] { app.Urls.Single(), user.Id.ToString(), workspace.ToString(),
                    devices[i].ToString(), sessions[i].ToString(), token, i == 0 ? "writer" : "reader" })
                    await peer.StandardInput.WriteLineAsync(value);
                await Expect(i, "loaded");
            }
            await Step(0, "publish", "published");
            await Step(1, "observe", "observed");
            Console.WriteLine("PASS Browser two desktop processes observed restored bookmark, history and settings through loopback HTTP.");
            Volatile.Write(ref control, 1);
            await Step(1, "takeover", "done");
            await Step(0, "revoked", "done");
            foreach (var peer in peers)
            {
                await peer.WaitForExitAsync(ct);
                TestAssert.Equal(0, peer.ExitCode, "Peer exit");
            }
            Console.WriteLine("PASS Browser observer refused delete, new controller deleted both rows, previous controller received 403 and refreshed.");
            await app.StopAsync(ct);
        }
        finally
        {
            foreach (var peer in peers)
            {
                if (!peer.HasExited) peer.Kill();
                await peer.WaitForExitAsync();
                peer.Dispose();
            }
            root.Delete(true);
        }
    }
}
