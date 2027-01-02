using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Net.Http.Json;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class OptimizationChecks
{
    private sealed class EarlierReview : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(-3);
    }

    public static async Task RunAsync(string root)
    {
        ObservabilityChecks.VerifyProtocolAndSanitization();
        var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions());
        foreach (var input in new[]
        {
            "{\"password\":\"example secret\"}", "{'token':'example secret'}",
            "secret=\"example secret\"", "{\"API_KEY\":\"example\\\"secret\"}",
            "password=\"example secret", "token='example secret", "password=example secret"
        })
        {
            TestAssert.True(!sanitizer.SanitizeSummary(input).Contains("example", StringComparison.Ordinal), "Quoted secrets must be redacted");
            TestAssert.True(!sanitizer.SanitizeException(new InvalidOperationException(input)).Summary.Contains("example", StringComparison.Ordinal), "Exception secrets must be redacted");
        }
        TestAssert.Equal("ordinary message", sanitizer.SanitizeSummary("ordinary message"), "Normal text must survive");
        TestAssert.Equal(8, sanitizer.SanitizeSummary("password=\"example secret\"", 8).Length, "Truncation follows redaction");
        var longInput = "token=\"example secret\", message=" + new string('x', 100000);
        var boundedSummary = sanitizer.SanitizeSummary(longInput);
        TestAssert.True(boundedSummary.Length == 1024 && !boundedSummary.Contains("example", StringComparison.Ordinal), "Long input is redacted before its output is bounded");

        var memory = new InMemoryBrowserRepository();
        VerifyOwnership(memory);
        var user = Guid.NewGuid();
        Parallel.For(0, 1000, _ => memory.UpsertHistory(static () => { }, user, "Same", "https://same.test"));
        TestAssert.Equal(1000, memory.ListHistory(user, 0, 1).Single().VisitCount, "Concurrent visits must not lose increments");
        Parallel.For(0, 1000, _ => memory.UpsertBookmark(static () => { }, user, "Same", "https://same.test"));
        TestAssert.Equal(1, memory.ListBookmarks(user, 0, 500).Count, "Concurrent upserts must not leave duplicate IDs");
        TestAssert.True(memory.DeleteBookmark(static () => { }, user, memory.ListBookmarks(user, 0, 1).Single().Id), "Concurrent bookmark remains deletable");
        TestAssert.Equal(0, memory.ListBookmarks(user, 0, 1).Count, "Deletion clears both indexes");
        var snapshot = memory.UpsertHistory(static () => { }, user, "Copy", "https://snapshot.test");
        memory.UpsertHistory(static () => { }, user, "Copy", "https://snapshot.test");
        TestAssert.Equal(1, snapshot.VisitCount, "Returned history snapshots are immutable relative to later writes");
        var race = new BusinessRemovalScope(user, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Parallel.For(0, 500, i =>
        {
            var entry = memory.UpsertBookmark(static () => { }, user, "Race", $"https://race.test/{i % 20}");
            if (i % 3 == 0) memory.DeleteBookmark(static () => { }, user, entry.Id);
            if (i % 7 == 0)
            {
                var review = BookmarkRemoval.Review(race, ((IBrowserRepository)memory).InspectBookmarks(user));
                BookmarkRemoval.Apply(race, memory, new(review, review.DataId), () => true, default);
            }
        });
        foreach (var entry in memory.ListBookmarks(user, 0, 500))
            TestAssert.True(memory.DeleteBookmark(static () => { }, user, entry.Id), "Every remaining URL index has a deletable ID after mixed writes");

        var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite($"Data Source={Path.Combine(root, "browser.db")}").Options;
        using var db = new RelaxKonOsDbContext(options);
        db.Database.EnsureCreated();
        var sqlite = new SqliteBrowserRepository(db);
        VerifyOwnership(sqlite);
        foreach (IBrowserRepository data in new IBrowserRepository[] { sqlite, memory })
        {
            var subject = Guid.NewGuid();
            var foreign = Guid.NewGuid();
            var restoreId = Guid.NewGuid();
            var entries = Enumerable.Range(0, 501).Select(i => new CreateBookmarkRequest("Page", $"https://restore.test/{i}")).ToArray();
            TestAssert.True(data.MergeBookmarks(restoreId, entries, () => false) == null &&
                data.SnapshotBookmarks(restoreId).Count == 0, "Rejected restore left partial rows.");
            TestAssert.True(data.MergeBookmarks(restoreId, entries, () => true) == 501 &&
                data.MergeBookmarks(restoreId, entries, () => true) == 0, "Retry after canceled restore lost rows.");
            Console.WriteLine($"PASS {data.GetType().Name} rollback at final restore check, 501-row retry and replay.");
            var scope = new BusinessRemovalScope(subject, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            data.UpsertHistory(static () => { }, subject, "one", "https://one.example/");
            data.UpsertHistory(static () => { }, foreign, "other", "https://one.example/");
            HistoryRemovalReview PreviewHistory() => HistoryRemoval.Review(scope, data.InspectHistory(subject));
            HistoryRemovalReceipt? Remove(HistoryRemovalReview plan) =>
                HistoryRemoval.Apply(scope, data, new(plan, plan.DataId), () => true, default);
            var before = PreviewHistory();
            data.UpsertHistory(static () => { }, subject, "one", "https://one.example/");
            TestAssert.True(Remove(before) == null, "Visit increment must invalidate history review");
            before = PreviewHistory();
            data.UpsertHistory(static () => { }, subject, "two", "https://two.example/");
            TestAssert.True(Remove(before) == null && Remove(HistoryRemoval.Review(scope, data.InspectHistory(subject),
                new EarlierReview())) == null, "Changed or expired history review accepted");
            var history = PreviewHistory();
            var forged = BookmarkRemoval.Review(scope, data.InspectHistory(subject));
            TestAssert.True(Remove(history with { PlanId = forged.PlanId, ExpiresAt = forged.ExpiresAt, Proof = forged.Proof }) == null &&
                HistoryRemoval.Apply(new(subject, scope.WorkspaceId, Guid.NewGuid(), Guid.NewGuid()), data,
                    new(history, history.DataId), () => true, default) == null, "Cross-purpose or session reuse");
            int calls = 0;
            TestAssert.True(HistoryRemoval.Apply(scope, data, new(history, history.DataId), () => ++calls == 1, default) == null &&
                calls == 2 && data.InspectHistory(subject).Count == 2 &&
                data.FindHistoryRemoval(subject, scope.WorkspaceId, history.PlanId) == null, "History rollback failed");
            if (data == sqlite)
            {
                db.Database.ExecuteSqlRaw("CREATE TRIGGER history_side_effect AFTER DELETE ON history_entries BEGIN DELETE FROM bookmarks; END");
                TestAssert.True(Remove(history) == null, "History deletion allowed a trigger");
                db.Database.ExecuteSqlRaw("DROP TRIGGER history_side_effect");
                db.Database.ExecuteSqlRaw("CREATE TABLE dependent_history (entry TEXT REFERENCES history_entries(Id) ON DELETE CASCADE)");
                TestAssert.True(Remove(history) == null, "History deletion allowed a cascade");
                db.Database.ExecuteSqlRaw("DROP TABLE dependent_history");
            }
            var cleared = Remove(history);
            TestAssert.True(cleared?.Removed == 2 && Remove(history) == null && data.InspectHistory(subject).Count == 0 &&
                data.InspectHistory(foreign).Count == 1 && data.FindHistoryRemoval(subject, scope.WorkspaceId, history.PlanId) == cleared &&
                data.FindHistoryRemoval(subject, Guid.NewGuid(), history.PlanId) == null &&
                data.FindHistoryRemoval(foreign, scope.WorkspaceId, history.PlanId) == null, "History receipt isolation or replay");
            if (data == sqlite)
            {
                using var reopened = new RelaxKonOsDbContext(options);
                IBrowserRepository persisted = new SqliteBrowserRepository(reopened);
                TestAssert.True(persisted.FindHistoryRemoval(subject, scope.WorkspaceId, history.PlanId) == cleared,
                    "History receipt must survive a fresh database connection");
            }
            data.UpsertBookmark(static () => { }, foreign, "foreign", "https://other.example/");
            data.UpsertBookmark(static () => { }, subject, "first", "https://one.example/");
            var review = BookmarkRemoval.Review(scope, data.InspectBookmarks(subject));
            BookmarkRemovalReceipt? Apply(BookmarkRemovalReview plan, bool allow = true) =>
                BookmarkRemoval.Apply(scope, data, new(plan, plan.DataId), () => allow, default);
            var expired = BookmarkRemoval.Review(scope, data.InspectBookmarks(subject), new EarlierReview());
            TestAssert.True(Apply(expired) == null && data.InspectBookmarks(subject).Count == 1, "Expired proof accepted");
            data.UpsertBookmark(static () => { }, subject, "changed", "https://one.example/");
            TestAssert.True(Apply(review) == null, "Title change must invalidate removal");
            review = BookmarkRemoval.Review(scope, data.InspectBookmarks(subject));
            data.UpsertBookmark(static () => { }, subject, "added", "https://two.example/");
            TestAssert.True(Apply(review) == null && data.InspectBookmarks(subject).Count == 2, "New bookmark lost");
            review = BookmarkRemoval.Review(scope, data.InspectBookmarks(subject));
            TestAssert.True(Apply(review, false) == null && data.InspectBookmarks(subject).Count == 2, "Lost controller deleted rows");
            int checks = 0;
            TestAssert.True(BookmarkRemoval.Apply(scope, data, new(review, review.DataId), () => ++checks == 1, default) == null &&
                checks == 2 && data.InspectBookmarks(subject).Count == 2 &&
                data.FindBookmarkRemoval(subject, scope.WorkspaceId, review.PlanId) == null,
                "Lost authorization before commit must roll back deletion and receipt together.");
            if (data == sqlite)
            {
                db.Database.ExecuteSqlRaw("CREATE TRIGGER unexpected AFTER DELETE ON bookmarks BEGIN DELETE FROM bookmarks; END");
                TestAssert.True(Apply(review) == null && data.InspectBookmarks(subject).Count == 2,
                    "Unexpected trigger was allowed to extend the selection.");
                db.Database.ExecuteSqlRaw("DROP TRIGGER unexpected");
            }
            TestAssert.True(Apply(review)?.Removed == 2 && Apply(review) == null &&
                data.InspectBookmarks(foreign).Count == 1, "Removal replay or account isolation failed");
            var expected = new BookmarkRemovalReceipt(review.PlanId, review.DataId, 2);
            TestAssert.True(data.FindBookmarkRemoval(subject, scope.WorkspaceId, review.PlanId) == expected &&
                data.FindBookmarkRemoval(foreign, scope.WorkspaceId, review.PlanId) == null &&
                data.FindBookmarkRemoval(subject, Guid.NewGuid(), review.PlanId) == null, "Receipt ownership mismatch.");
            if (data == sqlite)
            {
                using var reopened = new RelaxKonOsDbContext(options);
                IBrowserRepository durable = new SqliteBrowserRepository(reopened);
                TestAssert.True(durable.FindBookmarkRemoval(subject, scope.WorkspaceId, review.PlanId) == expected,
                    "Receipt must survive reopening the database.");
            }
        }
        foreach (var count in new[] { 1000, 10000 })
        {
            var capacityUser = Guid.NewGuid();
            var rows = Enumerable.Range(0, count).Select(i => new Bookmark
            {
                Id = Guid.NewGuid(), UserId = capacityUser, Title = $"Item {i:D5}", Url = $"https://test.local/{i}", CreatedAt = DateTimeOffset.UtcNow
            }).ToArray();
            db.Bookmarks.AddRange(rows);
            db.SaveChanges();
            db.ChangeTracker.Clear();
            sqlite.ListBookmarks(capacityUser, 0, 100); // warm the query
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            var page = sqlite.ListBookmarks(capacityUser, 0, 100);
            timer.Stop();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            TestAssert.Equal(100, page.Count, "Large catalogs are bounded");
            TestAssert.Equal(500, sqlite.ListBookmarks(capacityUser, 0, int.MaxValue).Count, "Oversized queries are bounded");
            TestAssert.Equal(1, sqlite.ListBookmarks(capacityUser, -1, 0).Count, "Zero limit cannot mean unlimited");
            var next = sqlite.ListBookmarks(capacityUser, 100, 100);
            TestAssert.True(!page.Select(x => x.Id).Intersect(next.Select(x => x.Id)).Any(), "Pages must not overlap for an unchanged catalog");
            var exact = sqlite.ListBookmarks(capacityUser, 0, 1, rows[^1].Url);
            TestAssert.Equal(rows[^1].Id, exact.Single().Id, "URL lookup finds bookmarks outside the first page");
            var pageBytes = JsonSerializer.SerializeToUtf8Bytes(page.Select(item => item.ToDto())).Length;
            db.Bookmarks.AsNoTracking().Where(item => item.UserId == capacityUser).OrderBy(item => item.Title).ToList();
            var baselineAllocated = GC.GetAllocatedBytesForCurrentThread();
            var baselineTimer = Stopwatch.StartNew();
            var baseline = db.Bookmarks.AsNoTracking().Where(item => item.UserId == capacityUser).OrderBy(item => item.Title).ToList();
            baselineTimer.Stop();
            baselineAllocated = GC.GetAllocatedBytesForCurrentThread() - baselineAllocated;
            var baselineBytes = JsonSerializer.SerializeToUtf8Bytes(baseline.Select(item => item.ToDto())).Length;
            Console.WriteLine($"Browser {count} rows: full query {baselineTimer.Elapsed.TotalMilliseconds:F2} ms/{baselineAllocated} bytes allocated/{baselineBytes} response bytes; 100-item query {timer.Elapsed.TotalMilliseconds:F2} ms/{allocated} bytes allocated/{pageBytes} response bytes");
        }
        await EventAlertChecks.VerifyAppendProjectionAndRecoveryAsync(root);
        await VerifyBrowserHttpAsync(root);
        await VerifyReadSnapshotsAsync(root);
        await BenchmarkEventsAsync(root);
        Console.WriteLine("Optimization ownership, capacity, sanitization and event checks passed.");
    }

    private static void VerifyOwnership(IBrowserRepository repo)
    {
        var owner = Guid.NewGuid(); var other = Guid.NewGuid();
        var bookmark = repo.UpsertBookmark(static () => { }, owner, "Owned", "https://owned.test");
        var history = repo.UpsertHistory(static () => { }, owner, "Owned", "https://owned.test");
        static void Revoked() => throw new UnauthorizedAccessException();
        foreach (var denied in new Action[]
        {
            () => repo.UpsertBookmark(Revoked, owner, "changed", bookmark.Url),
            () => repo.UpsertBookmark(Revoked, owner, "new", "https://denied.test"),
            () => repo.DeleteBookmark(Revoked, owner, bookmark.Id),
            () => repo.UpsertHistory(Revoked, owner, "changed", history.Url),
            () => repo.UpsertHistory(Revoked, owner, "new", "https://denied.test"),
            () => repo.DeleteHistory(Revoked, owner, history.Id)
        })
        {
            try { denied(); throw new Exception("Revoked browser mutation succeeded."); }
            catch (UnauthorizedAccessException) { }
            TestAssert.True(repo.ListBookmarks(owner, 0, 10) is [{ Title: "Owned" }] &&
                repo.ListHistory(owner, 0, 10) is [{ Title: "Owned", VisitCount: 1 }], "Denied mutation persisted.");
        }
        Console.WriteLine($"PASS {repo.GetType().Name} revoked add, edit, visit and delete leave both collections unchanged.");
        TestAssert.True(!repo.DeleteBookmark(static () => { }, other, bookmark.Id), "Foreign bookmark deletion must be rejected");
        TestAssert.True(!repo.DeleteHistory(static () => { }, other, history.Id), "Foreign history deletion must be rejected");
        TestAssert.Equal(1, repo.ListBookmarks(owner, 0, 100).Count, "Foreign deletion preserves bookmark");
        TestAssert.True(repo.DeleteBookmark(static () => { }, owner, bookmark.Id), "Owner can delete after foreign rejection");
        TestAssert.True(repo.DeleteHistory(static () => { }, owner, history.Id), "Owner can delete history after foreign rejection");
        TestAssert.True(!repo.DeleteBookmark(static () => { }, owner, bookmark.Id), "Repeated bookmark delete is false");
        TestAssert.Equal(0, repo.InspectHistory(owner).Count, "Both history indexes are cleared");
        for (var i = 0; i < 12; i++) repo.UpsertHistory(static () => { }, owner, $"History {i}", $"https://history.test/{i}");
        TestAssert.Equal(1, repo.ListHistory(owner, 0, 0).Count, "History zero limit is bounded");
        TestAssert.Equal(5, repo.ListHistory(owner, 0, 5).Count, "History page size is honored");
        TestAssert.True(!repo.ListHistory(owner, 0, 5).Select(x => x.Id).Intersect(repo.ListHistory(owner, 5, 5).Select(x => x.Id)).Any(), "History pages do not overlap");
        TestAssert.Equal(0, repo.ListHistory(other, 0, 100).Count, "History is isolated by user");
    }

    public static async Task BenchmarkEventsAsync(string root)
    {
        var store = new EventAlertStore(new TestHostEnvironment(root), new EventAlertsOptions { DatabasePath = "event-benchmark.db" }, new ObservabilitySanitizer(new ObservabilityOptions()));
        var publisher = new OperationalEventPublisher(store, new ObservabilitySanitizer(new ObservabilityOptions()));
        for (var i = 0; i < 1000; i++)
            await publisher.PublishAsync(new($"seed-{i}", "deployment.operation_failed", Guid.NewGuid(), Guid.NewGuid(), "deployment.build_failed"));
        var latencies = new System.Collections.Concurrent.ConcurrentBag<double>();
        var timer = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++)
            {
                var started = Stopwatch.GetTimestamp();
                if (worker == 0)
                    await publisher.PublishAsync(new($"mixed-{i}", "deployment.operation_failed", Guid.NewGuid(), Guid.NewGuid(), "deployment.build_failed"));
                else
                    await store.ListEventsAsync(100, null, null, null, null, CancellationToken.None);
                latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        })));
        var sorted = latencies.Order().ToArray();
        Console.WriteLine($"Event mixed 8 workers/800 operations: {timer.Elapsed.TotalMilliseconds:F1} ms; P50 {sorted[400]:F2}, P95 {sorted[760]:F2}, P99 {sorted[792]:F2} ms; writes/s {100 / timer.Elapsed.TotalSeconds:F1}");
        var all = new HashSet<Guid>(); string? cursor = null;
        do
        {
            var page = await store.ListEventsAsync(100, cursor, null, null, null, CancellationToken.None);
            foreach (var item in page.Items) TestAssert.True(all.Add(item.EventId), "Event pagination cannot duplicate IDs");
            cursor = page.NextCursor;
        } while (cursor is not null);
        TestAssert.Equal(1100, all.Count, "Mixed load preserves every event");
        var alerts = new HashSet<Guid>(); cursor = null;
        do
        {
            var page = await store.ListAlertsAsync(100, cursor, null, null, CancellationToken.None);
            foreach (var item in page.Items) TestAssert.True(alerts.Add(item.AlertId), "Alert pagination cannot duplicate IDs");
            cursor = page.NextCursor;
        } while (cursor is not null);
        TestAssert.Equal(1100, alerts.Count, "All alerts remain queryable after mixed load");
    }

    private static async Task VerifyReadSnapshotsAsync(string root)
    {
        var options = new EventAlertsOptions { DatabasePath = "snapshot-check.db" };
        var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions());
        var store = new EventAlertStore(new TestHostEnvironment(root), options, sanitizer);
        // Concurrent first-use initialization must not race the schema creation.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => store.ListAlertsAsync(1, null, null, null, CancellationToken.None))));
        var publisher = new OperationalEventPublisher(store, sanitizer);
        await publisher.PublishAsync(new("snapshot-event", "deployment.operation_failed", Guid.NewGuid(), Guid.NewGuid(), "deployment.build_failed"));
        var alert = (await store.ListAlertsAsync(10, null, null, null, CancellationToken.None)).Items.Single();
        using var connection = new SqliteConnection($"Data Source={Path.Combine(root, options.DatabasePath)}");
        connection.Open();
        using (var transaction = connection.BeginTransaction())
        {
            using var delete = connection.CreateCommand(); delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM operational_events"; delete.ExecuteNonQuery();
            var detail = await store.GetDetailAsync(alert.AlertId, CancellationToken.None);
            TestAssert.Equal(1, detail!.Events.Count, "WAL readers see the committed detail snapshot during an uncommitted write");
            transaction.Rollback();
        }
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        try { await store.ListEventsAsync(10, null, null, null, null, canceled.Token); throw new InvalidOperationException("Canceled read unexpectedly succeeded"); }
        catch (OperationCanceledException) { }
        TestAssert.Equal(1, (await store.ListEventsAsync(10, null, null, null, null, CancellationToken.None)).Items.Count, "Cancellation and rollback preserve event state");
        await store.RunRetentionAsync(CancellationToken.None);
        TestAssert.Equal(1, (await store.ListEventsAsync(10, null, null, null, null, CancellationToken.None)).Items.Count, "Retention preserves recent events");
    }

    internal static async Task VerifyBrowserHttpAsync(string root, Guid? destination = null, Guid? recipient = null)
    {
        var owner = Guid.NewGuid(); var other = Guid.NewGuid();
        var repo = new InMemoryBrowserRepository();
        for (var i = 0; i < 550; i++)
        {
            repo.UpsertBookmark(static () => { }, owner, $"Page {i:D3}", $"https://http.test/{i}");
            repo.UpsertHistory(static () => { }, owner, $"Page {i:D3}", $"https://http.test/{i}");
        }
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IBrowserRepository>(repo);
        var users = new InMemoryUserRepository();
        var workspaces = new InMemoryWorkspaceRepository();
        var recoveryFile = Path.Combine(root, "recovery.key");
        BusinessRecoveryKeyChecks.Create(recoveryFile, RandomNumberGenerator.GetBytes(32));
        builder.Configuration["BusinessRecovery:HostId"] = Guid.NewGuid().ToString();
        foreach (var id in new[] { owner, other })
        {
            var user = users.Add(new()
            {
                Id = id, Username = id.ToString(), PlatformIdentity = id.ToString(),
                Platform = OperatingSystem.IsWindows() ? HostPlatformKind.Windows : HostPlatformKind.Linux
            });
            workspaces.Add(new() { Id = Guid.NewGuid(), UserId = id });
            var prefix = $"BusinessRecovery:Subjects:{user.Platform}:{user.PlatformIdentity}:";
            builder.Configuration[prefix + "Username"] = user.Username;
            builder.Configuration[prefix + "SubjectId"] = Guid.NewGuid().ToString();
            builder.Configuration[prefix + "KeyFile"] = recoveryFile;
        }
        builder.Services.AddSingleton<IUserRepository>(users);
        builder.Services.AddSingleton<IWorkspaceRepository>(workspaces);
        builder.Services.AddSingleton<IRegistryRepository, InMemoryRegistryRepository>();
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        builder.Services.AddAuthentication("Bearer").AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = false, ValidateAudience = false, ValidateIssuerSigningKey = true,
            IssuerSigningKey = key, ValidateLifetime = true
        });
        var current = true;
        var control = true;
        int revokeAfter = 0;
        string? replaceClaim = null;
        int checks = 0;
        builder.Services.AddAuthorization(options =>
            RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(
                options, (principal, write) =>
                {
                    if (replaceClaim is { } key && ++checks == 2)
                    {
                        var identity = (ClaimsIdentity)principal.Identity!;
                        if (identity.FindFirst(key) is { } previous) identity.RemoveClaim(previous);
                        identity.AddClaim(new Claim(key, Guid.NewGuid().ToString()));
                    }
                    return current && (!write || control) && (revokeAfter == 0 || --revokeAfter > 0);
                }));
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.MapBrowserEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        using (var unauthorized = await http.GetAsync(BrowserApiRoutes.Bookmarks))
            TestAssert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode, "Browser collections require authentication");
        var sessionId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var workspaceId = workspaces.FindByUserId(owner)!.Id;
        string Token(Guid user, string role = "controller") => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims: [new Claim(JwtRegisteredClaimNames.Sub, user.ToString("D")), new Claim("role", role),
                new Claim("sid", sessionId.ToString()), new Claim("device_id", deviceId.ToString()),
                new Claim("workspace_id", workspaceId.ToString())], expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        var first = await http.GetFromJsonAsync<BookmarkDto[]>(BrowserApiRoutes.Bookmarks);
        TestAssert.Equal(100, first!.Length, "HTTP defaults to a bounded bookmark page");
        foreach (var keyName in new[] { "sid", "workspace_id", "device_id", "app_id", ClaimTypes.NameIdentifier })
        {
            replaceClaim = keyName;
            checks = 0;
            using var denied = await http.GetAsync(BrowserApiRoutes.Bookmarks);
            TestAssert.True(denied.StatusCode == HttpStatusCode.Forbidden && denied.Headers.CacheControl?.NoStore == true,
                "A changed browser origin received the original rows.");
            checks = 0;
            using var change = await http.PostAsJsonAsync(BrowserApiRoutes.BookmarksCreate,
                new CreateBookmarkRequest("denied", "https://denied.test/"));
            TestAssert.True(change.StatusCode == HttpStatusCode.Forbidden && repo.SnapshotBookmarks(owner).Count == 550,
                "A changed origin wrote to the original account.");
            replaceClaim = null;
        }
        Console.WriteLine("PASS browser reads and writes refused changes to session, workspace, device, application or user during authorization.");
        TestAssert.Equal(500, (await http.GetFromJsonAsync<BookmarkDto[]>(BrowserApiRoutes.Bookmarks + "?limit=10000"))!.Length, "HTTP enforces bookmark maximum");
        var next = await http.GetFromJsonAsync<BookmarkDto[]>(BrowserApiRoutes.Bookmarks + "?offset=100&limit=100");
        TestAssert.True(!first.Select(x => x.Id).Intersect(next!.Select(x => x.Id)).Any(), "HTTP bookmark offset reaches the next page");
        const string exactUrl = "https://http.test/549";
        using var retiredLookup = await http.GetAsync(BrowserApiRoutes.Bookmarks + "?url=https%3A%2F%2Fhttp.test%2F549&limit=1");
        TestAssert.Equal(HttpStatusCode.BadRequest, retiredLookup.StatusCode, "Retired URL query still accepted");
        async Task<BookmarkDto?> LookupAsync()
        {
            using var result = await http.PostAsJsonAsync(BrowserApiRoutes.BookmarkLookup, new BookmarkLookupRequest(exactUrl));
            TestAssert.True(result.IsSuccessStatusCode && result.Headers.CacheControl?.NoStore == true, "Lookup was denied or cacheable");
            return (await result.Content.ReadFromJsonAsync<BookmarkLookupResult>())!.Bookmark;
        }
        TestAssert.Equal(exactUrl, (await LookupAsync())!.Url, "HTTP exact lookup reaches unloaded bookmarks");
        foreach (var address in new[] { "https://user:pass@example.test/", "file:///private", "https://example.test/\n", "https://example.test/" + new string('x', 8192) })
        {
            using var rejected = await http.PostAsJsonAsync(BrowserApiRoutes.BookmarkLookup, new BookmarkLookupRequest(address));
            using var history = await http.PostAsJsonAsync(BrowserApiRoutes.HistoryCreate, new CreateHistoryEntryRequest("test", address));
            using var home = await http.PutAsJsonAsync(BrowserApiRoutes.Settings, BrowserSettingsDto.Default with { HomePage = address });
            TestAssert.True(new[] { rejected, history, home }.All(r => r.StatusCode == HttpStatusCode.BadRequest),
                "Unfit address reached browser sync.");
        }
        Console.WriteLine("PASS Browser body lookup outside first page, legacy query refused, private and malformed addresses refused in lookup, history and settings.");
        TestAssert.Equal(1, (await http.GetFromJsonAsync<HistoryEntryDto[]>(BrowserApiRoutes.History + "?limit=0"))!.Length, "HTTP history zero is bounded");
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(other));
        TestAssert.True(await LookupAsync() == null, "Foreign lookup disclosed a bookmark.");
        using (var denied = await http.DeleteAsync(BrowserApiRoutes.BookmarksDelete.Replace("{id}", first[0].Id.ToString("D"))))
            TestAssert.Equal(HttpStatusCode.NotFound, denied.StatusCode, "HTTP foreign delete is rejected");
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        using (var deleted = await http.DeleteAsync(BrowserApiRoutes.BookmarksDelete.Replace("{id}", first[0].Id.ToString("D"))))
            TestAssert.Equal(HttpStatusCode.NoContent, deleted.StatusCode, "HTTP owner can delete after rejection");
        var registeredWorkspace = workspaceId;
        workspaceId = Guid.NewGuid();
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        using (var foreignSettings = await http.GetAsync(BrowserApiRoutes.Settings))
            TestAssert.Equal(HttpStatusCode.Forbidden, foreignSettings.StatusCode, "Foreign workspace preferences disclosed.");
        using (var foreignWrite = await http.PutAsJsonAsync(BrowserApiRoutes.Settings, BrowserSettingsDto.Default))
            TestAssert.Equal(HttpStatusCode.Forbidden, foreignWrite.StatusCode, "Foreign workspace settings accepted.");
        workspaceId = registeredWorkspace;
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        revokeAfter = 2;
        using (var denied = await http.PutAsJsonAsync(BrowserApiRoutes.Settings, BrowserSettingsDto.Default with { HistoryEnabled = false }))
            TestAssert.Equal(HttpStatusCode.Forbidden, denied.StatusCode, "Late revocation ignored for settings.");
        TestAssert.True((await http.GetFromJsonAsync<BrowserSettingsDto>(BrowserApiRoutes.Settings))!.HistoryEnabled,
            "Revocation left a modified browser preference.");
        Console.WriteLine("PASS browser preferences reject foreign workspace and revoked writer without changing history consent.");
        using var settings = await http.PutAsJsonAsync(BrowserApiRoutes.Settings, BrowserSettingsDto.Default with { HistoryEnabled = false });
        settings.EnsureSuccessStatusCode();
        using var bulk = await http.DeleteAsync(BrowserApiRoutes.History);
        TestAssert.Equal(HttpStatusCode.MethodNotAllowed, bulk.StatusCode, "History deletion requires a review");
        using var query = await http.PostAsync(BrowserApiRoutes.HistoryRemovalReview + "?limit=1", null);
        TestAssert.Equal(HttpStatusCode.BadRequest, query.StatusCode, "History review rejects query parameters");
        using var historyPreview = await http.PostAsync(BrowserApiRoutes.HistoryRemovalReview, null);
        historyPreview.EnsureSuccessStatusCode();
        var historyReview = (await historyPreview.Content.ReadFromJsonAsync<HistoryRemovalReview>())!;
        TestAssert.True(historyReview.Count == 550 && historyPreview.Headers.CacheControl?.NoStore == true &&
            historyPreview.Headers.GetValues("Referrer-Policy").Single() == "no-referrer", "Review must cover unloaded history");
        var historyRequest = new HistoryRemovalRequest(historyReview, HistoryRemovalReview.Target);
        using var wrong = await http.PostAsJsonAsync(BrowserApiRoutes.HistoryRemovalApply,
            historyRequest with { ConfirmedDataId = BookmarkRemovalReview.Target });
        TestAssert.Equal(HttpStatusCode.Conflict, wrong.StatusCode, "Wrong confirmation accepted");
        using var clearedHistory = await http.PostAsJsonAsync(BrowserApiRoutes.HistoryRemovalApply, historyRequest);
        var historyReceipt = new HistoryRemovalReceipt(historyReview.PlanId, HistoryRemovalReview.Target, 550);
        var historyRoute = BrowserApiRoutes.HistoryRemovalReceipt.Replace("{planId}", historyReview.PlanId);
        TestAssert.True(clearedHistory.IsSuccessStatusCode &&
            await clearedHistory.Content.ReadFromJsonAsync<HistoryRemovalReceipt>() == historyReceipt &&
            await http.GetFromJsonAsync<HistoryRemovalReceipt>(historyRoute) == historyReceipt, "Full history receipt mismatch");
        using var duplicate = await http.PostAsJsonAsync(BrowserApiRoutes.HistoryRemovalApply, historyRequest);
        TestAssert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode, "Repeated history approval accepted");
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(other));
        using var foreignHistory = await http.GetAsync(historyRoute);
        TestAssert.Equal(HttpStatusCode.NotFound, foreignHistory.StatusCode, "Foreign history receipt leaked");
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        using var visit = await http.PostAsJsonAsync(BrowserApiRoutes.History, new CreateHistoryEntryRequest("private", "https://private.example/"));
        TestAssert.True(visit.StatusCode == HttpStatusCode.Conflict && repo.ListHistory(owner, 0, 1).Count == 0, "Disabled history rejected server side");
        foreach (var route in new[] { BrowserApiRoutes.Bookmarks, BrowserApiRoutes.History, BrowserApiRoutes.Settings })
        {
            revokeAfter = 2;
            using var revoked = await http.GetAsync(route);
            TestAssert.True(revoked.StatusCode == HttpStatusCode.Forbidden && revoked.Headers.CacheControl?.NoStore == true,
                "Browser returned stale data after revocation.");
        }
        revokeAfter = 2;
        using (var revoked = await http.PostAsync(BrowserApiRoutes.Backup, null))
            TestAssert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode, "Revoked export returned backup.");
        using var backup = await http.PostAsync(BrowserApiRoutes.Backup, null);
        backup.EnsureSuccessStatusCode();
        var file = (await backup.Content.ReadFromJsonAsync<BrowserBackup>())!;
        TestAssert.True(!System.Text.Encoding.UTF8.GetString(file.Data).Contains("http.test"), "No plain URLs in backup");
        if (destination.HasValue && recipient.HasValue)
            await BusinessTransferChecks.SendAsync("bookmarks", file.Data, recoveryFile, destination.Value, recipient.Value);
        using var retired = await http.DeleteAsync(BrowserApiRoutes.Bookmarks);
        TestAssert.Equal(HttpStatusCode.MethodNotAllowed, retired.StatusCode, "Bulk deletion must require review");
        using var preview = await http.PostAsync(BrowserApiRoutes.RemovalReview, null);
        preview.EnsureSuccessStatusCode();
        var review = (await preview.Content.ReadFromJsonAsync<BookmarkRemovalReview>())!;
        TestAssert.True(review.Count == 549 && preview.Headers.CacheControl?.NoStore == true &&
            !(await preview.Content.ReadAsStringAsync()).Contains("http.test"), "Review leaked or skipped rows");
        var receiptRoute = BrowserApiRoutes.RemovalReceipt.Replace("{planId}", review.PlanId);
        using var absentReceipt = await http.GetAsync(receiptRoute);
        TestAssert.True(absentReceipt.StatusCode == HttpStatusCode.NotFound && absentReceipt.Headers.CacheControl?.NoStore == true,
            "Uncommitted plan exposed a receipt.");
        var removal = new BookmarkRemovalRequest(review, BookmarkRemovalReview.Target);
        async Task Conflict(BookmarkRemovalRequest request)
        {
            using var rejected = await http.PostAsJsonAsync(BrowserApiRoutes.RemovalApply, request);
            TestAssert.True(rejected.StatusCode == HttpStatusCode.Conflict, "Unapproved deletion");
        }
        await Conflict(removal with { ConfirmedDataId = "proxy.subscriptions" });
        await Conflict(removal with { Review = review with { Count = 1 } });
        await Conflict(removal with { Review = review with { Proof = "invalid" } });
        await Conflict(removal with { Review = review with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) } });
        var savedSession = sessionId;
        sessionId = Guid.NewGuid();
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        await Conflict(removal);
        sessionId = savedSession;
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        using var removed = await http.PostAsJsonAsync(BrowserApiRoutes.RemovalApply, removal);
        removed.EnsureSuccessStatusCode();
        TestAssert.Equal(new BookmarkRemovalReceipt(review.PlanId, review.DataId, 549),
            (await removed.Content.ReadFromJsonAsync<BookmarkRemovalReceipt>())!, "Reviewed account removal");
        await Conflict(removal);
        sessionId = Guid.NewGuid();
        deviceId = Guid.NewGuid();
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        using var foundReceipt = await http.GetAsync(receiptRoute);
        TestAssert.True(foundReceipt.Headers.CacheControl?.NoStore == true &&
            await foundReceipt.Content.ReadFromJsonAsync<BookmarkRemovalReceipt>() == new BookmarkRemovalReceipt(review.PlanId, review.DataId, 549),
            "New control session could not verify the original receipt.");
        var savedWorkspace = workspaceId;
        workspaceId = Guid.NewGuid();
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        using var otherWorkspace = await http.GetAsync(receiptRoute);
        TestAssert.Equal(HttpStatusCode.NotFound, otherWorkspace.StatusCode, "Cross-workspace receipt disclosure");
        workspaceId = savedWorkspace;
        Console.WriteLine("PASS reviewed bookmark removal, 549 records, session binding, confirmation, replay refusal and receipt lookup.");
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(other));
        using var foreignReceipt = await http.GetAsync(receiptRoute);
        TestAssert.Equal(HttpStatusCode.NotFound, foreignReceipt.StatusCode, "Cross-user receipt disclosure");
        using var foreign = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, file);
        TestAssert.True(foreign.StatusCode == HttpStatusCode.Conflict && repo.SnapshotBookmarks(other).Count == 0, "Cross-user restore blocked even with matching key");
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        var marked = new BrowserBackup(BusinessTransferChecks.WithCredentialWatermark(file.Data, recoveryFile));
        using (var invalid = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, marked))
            TestAssert.True(invalid.StatusCode == HttpStatusCode.Conflict &&
                (await invalid.Content.ReadAsStringAsync()).Contains("RevocationConflict") && repo.SnapshotBookmarks(owner).Count == 0,
                "A credential watermark crossed the bookmark removal boundary.");
        Console.WriteLine("PASS authenticated nonzero watermark rejected after reviewed bookmark removal, no rows restored.");
        var platform = users.FindById(owner)!.Platform;
        var ownerKey = $"BusinessRecovery:Subjects:{platform}:{owner}:SubjectId";
        var otherKey = $"BusinessRecovery:Subjects:{platform}:{other}:SubjectId";
        var previous = builder.Configuration[otherKey];
        builder.Configuration[otherKey] = builder.Configuration[ownerKey];
        using (var ambiguous = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, file))
            TestAssert.True(ambiguous.StatusCode == HttpStatusCode.Conflict && repo.SnapshotBookmarks(owner).Count == 0,
                "Duplicate recovery subject binding accepted.");
        builder.Configuration[otherKey] = previous;
        revokeAfter = 2;
        using (var revoked = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, file))
            TestAssert.True(revoked.StatusCode == HttpStatusCode.Forbidden && repo.SnapshotBookmarks(owner).Count == 0,
                "Revoked restore modified the account.");
        replaceClaim = "sid";
        checks = 0;
        using (var stale = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, file))
            TestAssert.True(stale.StatusCode == HttpStatusCode.Forbidden && repo.SnapshotBookmarks(owner).Count == 0,
                "Replaced session restored another session's bookmarks.");
        replaceClaim = null;
        Console.WriteLine("PASS browser late read, export and restore revocation, replacement session and duplicate recovery subject refusal.");
        using var recovered = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, file);
        TestAssert.Equal(new BrowserRestoreResult(549, 0), (await recovered.Content.ReadFromJsonAsync<BrowserRestoreResult>())!, "Restore spans multiple pages");
        using var replay = await http.PostAsJsonAsync(BrowserApiRoutes.Restore, file);
        TestAssert.Equal(new BrowserRestoreResult(0, 549), (await replay.Content.ReadFromJsonAsync<BrowserRestoreResult>())!, "Repeat restore preserves existing entries");
        async Task CheckObserverAsync()
        {
            _ = await LookupAsync();
            foreach (var route in new[] { BrowserApiRoutes.Bookmarks, BrowserApiRoutes.Settings, BrowserApiRoutes.History })
            {
                using var read = await http.GetAsync(route);
                TestAssert.Equal(HttpStatusCode.OK, read.StatusCode, "Observer read denied: " + route);
            }
            foreach (var (method, route) in new[]
            {
                (HttpMethod.Put, BrowserApiRoutes.Settings),
                (HttpMethod.Post, BrowserApiRoutes.Backup), (HttpMethod.Post, BrowserApiRoutes.Restore),
                (HttpMethod.Post, BrowserApiRoutes.BookmarksCreate), (HttpMethod.Post, BrowserApiRoutes.RemovalReview),
                (HttpMethod.Post, BrowserApiRoutes.RemovalApply), (HttpMethod.Get, receiptRoute),
                (HttpMethod.Delete, BrowserApiRoutes.Bookmarks + "/" + first[0].Id),
                (HttpMethod.Post, BrowserApiRoutes.HistoryCreate), (HttpMethod.Post, BrowserApiRoutes.HistoryRemovalReview),
                (HttpMethod.Post, BrowserApiRoutes.HistoryRemovalApply), (HttpMethod.Get, historyRoute),
                (HttpMethod.Post, BrowserApiRoutes.HistoryUninstallReview),
                (HttpMethod.Post, BrowserApiRoutes.HistoryUninstallAuthorize),
                (HttpMethod.Post, BrowserApiRoutes.HistoryUninstallRevoke),
                (HttpMethod.Delete, BrowserApiRoutes.History + "/" + Guid.NewGuid())
            })
            {
                using var request = new HttpRequestMessage(method, route);
                using var response = await http.SendAsync(request);
                TestAssert.Equal(HttpStatusCode.Forbidden, response.StatusCode, $"Observer admitted to {method} {route}");
            }
        }
        control = false;
        await CheckObserverAsync();
        current = false;
        foreach (var route in new[] { BrowserApiRoutes.Bookmarks, BrowserApiRoutes.Settings, BrowserApiRoutes.History })
        {
            using var read = await http.GetAsync(route);
            TestAssert.Equal(HttpStatusCode.Forbidden, read.StatusCode, "Revoked session retained " + route);
        }
        current = control = true;
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner, "observer"));
        await CheckObserverAsync();
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token(owner));
        File.Delete(recoveryFile);
        using var missing = await http.PostAsync(BrowserApiRoutes.Backup, null);
        TestAssert.True(missing.StatusCode == HttpStatusCode.Conflict && !File.Exists(recoveryFile), "Lost recovery key is not replaced");
        await app.StopAsync();
    }
}
