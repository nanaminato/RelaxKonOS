using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using RelaxKonOS.Protocol.Browser;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.IdentityModel.Tokens;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class BrowserDesktopSyncChecks
{
    private sealed class StagedBrowserChange : SaveChangesInterceptor
    {
        internal Action? Next;
        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            if (Interlocked.Exchange(ref Next, null) is { } action)
            {
                TestAssert.True(result > 0 && eventData.Context?.Database.CurrentTransaction != null,
                    "Expected an uncommitted SQLite mutation.");
                action();
            }
            return result;
        }
    }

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
            builder.Services.AddScoped<IRegistryRepository, SqliteRegistryRepository>();
            var staged = new StagedBrowserChange();
            builder.Services.AddDbContext<RelaxKonOsDbContext>(o =>
                o.AddInterceptors(staged).UseSqlite($"Data Source={Path.Combine(root.FullName, "browser.db")};Pooling=False"));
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
            string Token(int i) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                claims: [new Claim("sub", user.Id.ToString()), new Claim("role", "controller"),
                    new Claim("sid", sessions[i].ToString()), new Claim("device_id", devices[i].ToString()),
                    new Claim("workspace_id", workspace.ToString())], expires: DateTime.UtcNow.AddMinutes(3),
                signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
            using (var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) })
            {
                http.DefaultRequestHeaders.Authorization = new("Bearer", Token(0));
                var record = new CreateBookmarkRequest("test", "https://temporary.example/");
                async Task<BookmarkDto[]> Read() =>
                    await http.GetFromJsonAsync<BookmarkDto[]>(BrowserApiRoutes.Bookmarks, ct) ?? throw new InvalidDataException();
                using var created = await http.PostAsJsonAsync(BrowserApiRoutes.BookmarksCreate, record, ct);
                created.EnsureSuccessStatusCode();
                var bookmark = (await Read()).Single();
                var route = BrowserApiRoutes.Bookmarks + "/" + bookmark.Id;
                using var exported = await http.PostAsync(BrowserApiRoutes.Backup, null, ct);
                exported.EnsureSuccessStatusCode();
                var backup = await exported.Content.ReadFromJsonAsync<BrowserBackup>(ct) ?? throw new InvalidDataException();

                void Transfer() => Volatile.Write(ref control, 1);
                async Task Denied(HttpResponseMessage response, int expected)
                {
                    using (response)
                        TestAssert.True(response.StatusCode == System.Net.HttpStatusCode.Forbidden &&
                            response.Headers.CacheControl?.NoStore == true && Volatile.Read(ref control) == 1,
                            "Transfer after staging did not reject the old writer.");
                    http.DefaultRequestHeaders.Authorization = new("Bearer", Token(1));
                    TestAssert.Equal(expected, (await Read()).Length, "New controller observed a rolled-back row.");
                    Volatile.Write(ref control, 0);
                    http.DefaultRequestHeaders.Authorization = new("Bearer", Token(0));
                }

                staged.Next = Transfer;
                await Denied(await http.PutAsJsonAsync(BrowserApiRoutes.Settings,
                    BrowserSettingsDto.Default with { HistoryEnabled = false }, RelaxKonOsJsonOptions.Default, ct), 1);
                TestAssert.True((await http.GetFromJsonAsync<BrowserSettingsDto>(BrowserApiRoutes.Settings, RelaxKonOsJsonOptions.Default, ct))!.HistoryEnabled,
                    "Stale controller changed SQLite browser preferences.");
                staged.Next = Transfer;
                await Denied(await http.DeleteAsync(route, ct), 1);
                staged.Next = Transfer;
                await Denied(await http.PostAsJsonAsync(BrowserApiRoutes.BookmarksCreate, record with { Title = "changed" }, ct), 1);
                TestAssert.Equal(bookmark.Title, (await Read()).Single().Title, "Denied edit changed the bookmark.");
                using var removed = await http.DeleteAsync(route, ct);
                removed.EnsureSuccessStatusCode();
                staged.Next = Transfer;
                await Denied(await http.PostAsJsonAsync(BrowserApiRoutes.BookmarksCreate, record, ct), 0);
                staged.Next = Transfer;
                await Denied(await http.PostAsJsonAsync(BrowserApiRoutes.Restore, backup, ct), 0);
                var alternate = Path.Combine(root.FullName, "alternate.key");
                BusinessRecoveryKeyChecks.Create(alternate, RandomNumberGenerator.GetBytes(32));
                staged.Next = () => config[binding + "KeyFile"] = alternate;
                using var changedKey = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, backup, ct);
                TestAssert.True(changedKey.StatusCode == System.Net.HttpStatusCode.Conflict && (await Read()).Length == 0,
                    "Restore committed after changing its key binding.");
                config[binding + "KeyFile"] = path;
                Console.WriteLine("PASS Browser SQLite staged preferences, insert, edit, delete and encrypted restore rolled back on controller transfer, changed recovery key refused.");
            }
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
                var token = Token(i);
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
