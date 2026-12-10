using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ModuleHost.Protocol;
using RelaxKonOS.ServerModules.Packaging;

namespace RelaxKonOS.Server.Endpoints;

internal static class ServerModuleManagementEndpoints
{
    private static readonly SemaphoreSlim PackageMutation = new(1, 1);
    internal const string ManagePolicy = "ServerModulesManage";
    internal static IEndpointRouteBuilder MapServerModuleManagementEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("").RequireAuthorization().WithTags("Server modules");
        group.MapGet(ServerModuleManagementRoutes.Detail, async (string moduleId, HttpContext http,
            RelaxKonOS.Server.Startup.ServerModules modules, ServerModuleContext context, CancellationToken ct) => await Respond(async () =>
        {
            var module = (await modules.DescribeAsync(http.RequestServices, context, ct)).SingleOrDefault(x => x.Id == moduleId);
            return module is null ? Problem("module-not-found", 404) : Results.Ok(ForActor(module, http.User));
        }));
        group.MapPost(ServerModuleManagementRoutes.Plans, async (ServerModulePlanRequest request, HttpContext http,
            ModuleManagementStore store, RelaxKonOS.Server.Startup.ServerModules modules, ServerModuleContext context, CancellationToken ct) =>
            await Respond(async () => Results.Ok(store.Preview(Actor(http.User), request,
                await modules.DescribeAsync(http.RequestServices, context, ct)))))
            .RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.Plan, (Guid planId, HttpContext http, ModuleManagementStore store) =>
            Respond(() => Task.FromResult<IResult>(Results.Ok(store.PlanStatus(Actor(http.User), planId)))))
            .RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.Apply, async (Guid planId, HttpContext http,
            ModuleManagementExecutor executor, RelaxKonOS.Server.Startup.ServerModules modules, ServerModuleContext context, CancellationToken ct) =>
            await Respond(async () => Results.Ok(executor.Apply(Actor(http.User), planId,
                await modules.DescribeAsync(http.RequestServices, context, ct)))))
            .AddEndpointFilter(SerializePackageMutationAsync)
            .RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.Operation, (Guid operationId, HttpContext http, ModuleManagementStore store) =>
            Respond(() => Task.FromResult<IResult>(Results.Ok(store.Operation(Actor(http.User), operationId)))))
            .RequireAuthorization(ManagePolicy);
        group.MapPut(ServerModuleManagementRoutes.DesktopDependency, async (Guid installationId,
            ServerDesktopDependencyRequest request, HttpContext http, ModuleManagementStore store,
            RelaxKonOS.Server.Startup.ServerModules modules, ServerModuleContext context, CancellationToken ct) => await Respond(async () =>
        {
            if (request.ServiceId != store.ServiceId) return Problem("module-server-mismatch", 409);
            if (request.RequiredModules is null || request.RequiredModules.Count is 0 or > 128)
                return Problem("module-desktop-dependency-invalid", 400);
            var inventory = await modules.DescribeAsync(http.RequestServices, context, ct);
            store.RegisterDesktopDependency(Actor(http.User), installationId, request.AppId, request.RequiredModules, inventory);
            return Results.Ok(new ServerDesktopDependencyReceipt(store.ServiceId, installationId));
        })).AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        group.MapDelete(ServerModuleManagementRoutes.DesktopDependency, (Guid installationId, string serviceId,
            HttpContext http, ModuleManagementStore store) => Respond(() =>
        {
            if (serviceId != store.ServiceId) return Task.FromResult(Problem("module-server-mismatch", 409));
            if (installationId == Guid.Empty) return Task.FromResult(Problem("module-desktop-dependency-invalid", 400));
            store.ReleaseDesktopDependency(Actor(http.User), installationId);
            return Task.FromResult<IResult>(Results.Ok(new ServerDesktopDependencyReceipt(store.ServiceId, installationId)));
        })).AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.Operations, (string? moduleId, int? offset, int? limit,
            HttpContext http, ModuleManagementStore store) => Respond(() => Task.FromResult<IResult>(
                Results.Ok(store.Operations(Actor(http.User), moduleId, offset ?? 0, limit ?? 25)))))
            .RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.Releases, (string moduleId, string sourceId, int? offset, int? limit, string? expectedCatalogRevision,
            ModuleManagementStore store, RelaxKonOS.Server.Startup.ServerModules modules, ServerModuleContext context) => Respond(() => Task.FromResult<IResult>(
                Results.Ok(ModulePackageReleaseDirectory.Read(context, store, modules, moduleId, sourceId, offset ?? 0, limit ?? 25, DateTimeOffset.UtcNow, expectedCatalogRevision)))));
        group.MapGet(ServerModuleManagementRoutes.ModuleStoreSearch, (string? q, string? sourceId, int? offset, int? limit,
            ServerModuleContext context) => Respond(() => Task.FromResult<IResult>(Results.Ok(ModulePackageStore.Search(
                context.ContentRootPath, context.Configuration, context.Environment, q, sourceId, offset ?? 0,
                limit ?? 25, DateTimeOffset.UtcNow)))))
            .RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.ModuleStoreSources, (ServerModuleContext context) =>
                Respond(() => Task.FromResult<IResult>(Results.Ok(ModulePackageStore.Sources(context.ContentRootPath,
                    context.Configuration, context.Environment, DateTimeOffset.UtcNow)))))
            .RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.ModuleStoreRefresh, async (ServerModuleCatalogRefreshRequest request,
            HttpContext http, ServerModuleContext context, CancellationToken cancellationToken) => await Respond(async () =>
        {
            if (!ModulePackageHostConfiguration.Identifier(request.SourceId)
                || request.ExpectedRevision != ModulePackageCatalogStore.InitialRevision
                && !Guid.TryParseExact(request.ExpectedRevision, "N", out _)
                || request.IdempotencyKey is not { Length: > 0 and <= 128 }
                || !request.IdempotencyKey.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'))
                return Problem("module-store-refresh-request-invalid", 400);
            var uri = request.CatalogUri ?? context.Configuration["ModulePackages:Sources:" + request.SourceId + ":CatalogUri"];
            if (string.IsNullOrWhiteSpace(uri)) return Problem("module-catalog-uri-invalid", 400);
            var envelope = await ModulePackageCatalogFetcher.FetchAsync(uri, cancellationToken: cancellationToken);
            var serviceId = ModuleManagementStore.ReadRecoveryReport(context.ContentRootPath).ServiceId;
            var policy = ModulePackageHostConfiguration.Source(context.Configuration, request.SourceId);
            using var catalog = new ModulePackageCatalogStore(context.ContentRootPath, serviceId, takeHostLock: false);
            var receipt = catalog.Accept(envelope, policy, ModulePackageHostConfiguration.Context(serviceId,
                    context.Configuration, context.Environment), request.ExpectedRevision, Actor(http.User),
                request.IdempotencyKey, DateTimeOffset.UtcNow);
            return Results.Ok(new ServerModuleCatalogReceiptDto(receipt.SourceId, receipt.Revision, receipt.Sequence,
                receipt.PayloadSha256, receipt.AcceptedAt));
        })).RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.ModuleStoreDownload, async (ServerModuleStoreDownloadRequest request,
            ServerModuleContext context, CancellationToken cancellationToken) => await Respond(async () =>
            Results.Ok(await ModulePackageDownloader.DownloadAsync(context.ContentRootPath, context.Configuration,
                context.Environment, request.SourceId, request.ReleaseId, DateTimeOffset.UtcNow,
                cancellationToken: cancellationToken))))
            .RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.ModuleHealth, async (RelaxKonOS.Server.Startup.ServerModules modules, ServerModuleContext context,
            CancellationToken cancellationToken) => Results.Ok(await modules.CheckHealthAsync(context.ContentRootPath, cancellationToken)))
            .RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.ModuleHosts, ([FromServices] ModuleHostSupervisor hosts) =>
            Results.Ok(new ServerModuleHostPageDto(hosts.Snapshot()))).RequireAuthorization(ManagePolicy);
        group.Map(ServerModuleManagementRoutes.ModuleHostProxy, async (string moduleId, string? path,
            HttpContext http, ServerModuleContext context, [FromServices] ModuleHostSupervisor hosts) =>
        {
            if (CloudProviderProtocol.IsProviderModule(moduleId) || moduleId == DatabaseObservationProtocol.ModuleId)
                return Results.NotFound();
            if (!hosts.Exists(moduleId)) return Results.NotFound();
            if (!hosts.CanAccess(moduleId, http.User))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (moduleId == CloudStorageApi.ModuleId)
            {
                var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
                var policy = HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
                    ? FileAuthorizationPolicies.Read : FileAuthorizationPolicies.Write;
                if (!(await authorization.AuthorizeAsync(http.User, null, policy)).Succeeded)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            if (path is not null && path.Split('/').Any(part => part is ".." or ".")) return Results.BadRequest();
            using var connection = hosts.AcquireConnection(moduleId);
            if (connection is null) return Results.NotFound();
            var target = new Uri(connection.Endpoint, (path ?? "") + http.Request.QueryString);
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(100) };
            var broker = http.RequestServices.GetService<CoreModulePrivilegeBroker>();
            var requestContext = broker?.IssueRequestContext(moduleId, connection.GenerationId, http.User);
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, connection.Stopping);
            try
            {
            using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), target);
            request.Headers.TryAddWithoutValidation(ModuleHostProtocol.ServiceTokenHeader, connection.ServiceToken);
            if (requestContext is not null)
                request.Headers.TryAddWithoutValidation(ModulePrivilegeProtocol.RequestContextHeader, requestContext);
            if (http.Request.ContentLength is > 0 || http.Request.Headers.ContainsKey("Transfer-Encoding"))
            {
                request.Content = new StreamContent(http.Request.Body);
                if (http.Request.ContentType is { Length: > 0 } contentType)
                    request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }
            if (http.Request.Headers.Accept.Count > 0)
                request.Headers.Accept.ParseAdd(string.Join(", ", http.Request.Headers.Accept));
            var subject = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
            if (subject is { Length: > 0 })
                request.Headers.TryAddWithoutValidation("X-RelaxKonOS-Module-User", subject);
            request.Headers.TryAddWithoutValidation("X-RelaxKonOS-Module-Role",
                CanManage(http.User) ? "admin" : "user");
            request.Headers.TryAddWithoutValidation("X-RelaxKonOS-Module-Request-Id", http.TraceIdentifier);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                stopping.Token);
            http.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers)
                if (!HopByHop(header.Key))
                    http.Response.Headers[header.Key] = header.Value.ToArray();
            foreach (var header in response.Content.Headers)
                if (!HopByHop(header.Key))
                    http.Response.Headers[header.Key] = header.Value.ToArray();
            http.Response.Headers.ContentLength = null;
            await response.Content.CopyToAsync(http.Response.Body, stopping.Token);
            return Results.Empty;
            }
            finally { if (requestContext is not null) broker!.ReleaseRequestContext(requestContext); }
        }).RequireAuthorization();
        group.MapGet(ServerModuleManagementRoutes.InstalledPackages, (ServerModuleContext context) => Respond(() =>
        {
            var current = InstalledModuleStore.Read(context.ContentRootPath);
            return Task.FromResult<IResult>(Results.Ok(new ServerInstalledModulePageDto(
                current.Select(module => InstalledDto(context.ContentRootPath, module, module)).ToArray())));
        })).RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.PackageVersions, (string moduleId, ServerModuleContext context) => Respond(() =>
        {
            if (!ModulePackageHostConfiguration.Identifier(moduleId)) return Task.FromResult<IResult>(Problem("module-request-invalid", 400));
            var current = InstalledModuleStore.Read(context.ContentRootPath).SingleOrDefault(module => module.ModuleId == moduleId);
            return Task.FromResult<IResult>(Results.Ok(new ServerInstalledModulePageDto(
                InstalledModuleStore.ReadVersions(context.ContentRootPath, moduleId)
                    .Select(module => InstalledDto(context.ContentRootPath, module, current)).ToArray())));
        })).RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.PackageOperations, (ServerModuleContext context) => Respond(() =>
            Task.FromResult<IResult>(Results.Ok(new ServerPackageOperationPageDto(
                ModulePackageOperationStore.Read(context.ContentRootPath)
                    .OrderByDescending(operation => operation.UpdatedAt)
                    .Select(OperationDto).ToArray())))))
            .RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.PackageOperation, (Guid operationId, ServerModuleContext context) => Respond(() =>
        {
            var operation = ModulePackageOperationStore.Read(context.ContentRootPath)
                .SingleOrDefault(item => item.OperationId == operationId);
            return Task.FromResult<IResult>(operation is null
                ? Problem("module-package-operation-not-found", 404)
                : Results.Ok(OperationDto(operation)));
        })).RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.PackageUpload, async (HttpRequest request,
            ServerModuleContext context, CancellationToken cancellationToken) => await Respond(async () =>
        {
            const long limit = 1L << 30;
            if (request.ContentLength is > limit) return Problem("module-package-upload-too-large", 413);
            var size = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (size is { IsReadOnly: false }) size.MaxRequestBodySize = limit;
            var directory = Path.Combine(context.ContentRootPath, "data", "module-management", "staging", "uploads");
            Directory.CreateDirectory(directory);
            var uploadId = Guid.NewGuid().ToString("N");
            var path = Path.Combine(directory, uploadId + ".rkmodule");
            var temporary = path + ".tmp";
            long bytes = 0;
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                65536, FileOptions.Asynchronous))
                {
                    var buffer = new byte[65536];
                    int read;
                    while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) != 0)
                    {
                        bytes += read;
                        if (bytes > limit)
                        {
                            try { File.Delete(temporary); } catch (IOException) { }
                            return Problem("module-package-upload-too-large", 413);
                        }
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                    await output.FlushAsync(cancellationToken);
                }
                if (bytes == 0) return Problem("module-package-upload-empty", 400);
                File.Move(temporary, path);
                return Results.Ok(new ServerModulePackageUploadDto(uploadId, bytes,
                    Convert.ToHexStringLower(hash.GetHashAndReset())));
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        })).RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.PackageInstall, async (ServerModulePackageInstallRequest request,
            ModuleManagementStore management, ServerModuleContext context, CancellationToken cancellationToken) => await Respond(async () =>
        {
            if (!ModulePackageHostConfiguration.Identifier(request.SourceId)
                || !ModulePackageHostConfiguration.Identifier(request.ReleaseId)
                || !Guid.TryParseExact(request.UploadId, "N", out _))
                return Problem("module-package-install-request-invalid", 400);
            var path = Path.Combine(context.ContentRootPath, "data", "module-management", "staging", "uploads",
                request.UploadId + ".rkmodule");
            if (!File.Exists(path)) return Problem("module-package-upload-not-found", 404);
            var inspected = await InstalledModuleInstaller.InspectAsync(context.ContentRootPath, context.Configuration,
                context.Environment, request.SourceId, path, request.ReleaseId, DateTimeOffset.UtcNow, false, cancellationToken);
            EnsurePackageMutationAllowed(management, inspected.Manifest.ModuleId);
            if (inspected.Manifest.Runtime == "module-host") return Problem("module-package-trust-plan-required", 409);
            var record = await InstalledModuleInstaller.InstallFromAcceptedCatalogAsync(context.ContentRootPath,
                context.Configuration, context.Environment, request.SourceId, path, request.ReleaseId,
                DateTimeOffset.UtcNow, cancellationToken);
            var previous = InstalledModuleStore.ReadVersions(context.ContentRootPath, record.ModuleId)
                .Where(module => module.Version != record.Version)
                .OrderByDescending(module => System.Version.Parse(module.Version)).FirstOrDefault();
            var operation = ModulePackageOperationStore.Record(context.ContentRootPath, "install", record,
                previous?.Version, DateTimeOffset.UtcNow);
            try { File.Delete(path); } catch (IOException) { }
            return Results.Ok(new ServerModulePackageInstallResultDto(operation.OperationId, InstalledDto(context.ContentRootPath, record, record)));
        })).AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.PackagePlans, async (ServerModulePackageInstallRequest request,
            HttpContext http, ServerModuleContext context, CancellationToken cancellationToken) => await Respond(async () =>
        {
            if (!ModulePackageHostConfiguration.Identifier(request.SourceId)
                || !ModulePackageHostConfiguration.Identifier(request.ReleaseId)
                || !Guid.TryParseExact(request.UploadId, "N", out _))
                return Problem("module-package-plan-request-invalid", 400);
            var path = Path.Combine(context.ContentRootPath, "data", "module-management", "staging", "uploads",
                request.UploadId + ".rkmodule");
            if (!File.Exists(path)) return Problem("module-package-upload-not-found", 404);
            var candidate = await InstalledModuleInstaller.InspectAsync(context.ContentRootPath, context.Configuration,
                context.Environment, request.SourceId, path, request.ReleaseId, DateTimeOffset.UtcNow,
                takeHostLock: false, cancellationToken, checkInstalledDependencies: false);
            var plan = ModulePackagePlanStore.Create(context.ContentRootPath, Actor(http.User), request.UploadId,
                candidate, DateTimeOffset.UtcNow);
            return Results.Ok(PlanDto(plan));
        })).AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.PackageAutoPlan, async (ServerModulePackageAutoPlanRequest request,
            HttpContext http, ServerModuleContext context, CancellationToken cancellationToken) => await Respond(async () =>
        {
            if (!Guid.TryParseExact(request.UploadId, "N", out _))
                return Problem("module-package-plan-request-invalid", 400);
            var path = Path.Combine(context.ContentRootPath, "data", "module-management", "staging", "uploads",
                request.UploadId + ".rkmodule");
            if (!File.Exists(path)) return Problem("module-package-upload-not-found", 404);
            var info = new FileInfo(path);
            await using var stream = File.OpenRead(path);
            var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
            var serviceId = ModuleManagementStore.ReadRecoveryReport(context.ContentRootPath).ServiceId;
            var document = ModulePackageCatalogStore.Read(context.ContentRootPath, serviceId);
            var candidates = new List<AcceptedModulePackageCandidate>();
            var missingDatabaseRuntimeFiles = false;
            foreach (var sourceId in document.Sources.Keys.OrderBy(id => id == "official" ? 0 : 1).ThenBy(id => id, StringComparer.Ordinal))
            {
                try
                {
                    var policy = ModulePackageHostConfiguration.Source(context.Configuration, sourceId);
                    var verified = ModulePackageCatalogStore.ReadCurrentCatalog(document, policy,
                        ModulePackageHostConfiguration.Context(serviceId, context.Configuration, context.Environment), DateTimeOffset.UtcNow);
                    foreach (var release in verified.Catalog.Releases.Where(release =>
                                 release.ArchiveSha256 == digest && release.ArchiveBytes == info.Length))
                    {
                        try
                        {
                            candidates.Add(await InstalledModuleInstaller.InspectAsync(context.ContentRootPath,
                                context.Configuration, context.Environment, sourceId, path, release.Manifest.ReleaseId,
                                DateTimeOffset.UtcNow, takeHostLock: false, cancellationToken));
                        }
                        catch (ModulePackageException error) when (error.ProblemCode == InstalledModuleInstaller.MissingDatabaseRuntimeFiles)
                        {
                            missingDatabaseRuntimeFiles = true;
                        }
                        catch (ModulePackageException) { }
                    }
                }
                catch (ModulePackageException) { }
            }
            var groups = candidates.GroupBy(candidate => (candidate.Manifest.ModuleId, candidate.Manifest.Version,
                candidate.ArchiveSha256)).ToArray();
            switch (groups.Length)
            {
                case 0:
                    return missingDatabaseRuntimeFiles ? Problem(InstalledModuleInstaller.MissingDatabaseRuntimeFiles, 409)
                        : Problem("module-package-upload-not-authorized", 404);
                case > 1:
                    return Problem("module-package-upload-ambiguous", 409);
            }

            var selected = groups[0].OrderBy(candidate => candidate.SourceId == "official" ? 0 : 1).First();
            var plan = ModulePackagePlanStore.Create(context.ContentRootPath, Actor(http.User), request.UploadId,
                selected, DateTimeOffset.UtcNow);
            return Results.Ok(PlanDto(plan));
        })).AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        group.MapGet(ServerModuleManagementRoutes.PackagePlan, (Guid planId, HttpContext http,
            ServerModuleContext context) => Respond(() => Task.FromResult<IResult>(Results.Ok(PlanDto(
                ModulePackagePlanStore.Get(context.ContentRootPath, planId, Actor(http.User), DateTimeOffset.UtcNow, allowExpired: true))))))
            .AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.PackagePlanApply, async (Guid planId, HttpContext http,
            ServerModuleContext context, CancellationToken cancellationToken) => await Respond(async () =>
        {
            var actor = Actor(http.User);
            var now = DateTimeOffset.UtcNow;
            var plan = ModulePackagePlanStore.Get(context.ContentRootPath, planId, actor, now);
            if (plan.AppliedOperationId is { } applied)
            {
                var target = InstalledModuleStore.ReadVersions(context.ContentRootPath, plan.ModuleId)
                    .SingleOrDefault(module => module.Version == plan.Version && module.ArtifactSha256 == plan.ArtifactSha256);
                var current = InstalledModuleStore.Read(context.ContentRootPath).SingleOrDefault(module => module.ModuleId == plan.ModuleId);
                return target is null ? Problem("module-package-plan-target-missing", 409)
                    : Results.Ok(new ServerModulePackageInstallResultDto(applied, InstalledDto(context.ContentRootPath, target, current)));
            }
            EnsurePackageMutationAllowed(http.RequestServices.GetRequiredService<ModuleManagementStore>(), plan.ModuleId);
            var path = Path.Combine(context.ContentRootPath, "data", "module-management", "staging", "uploads",
                plan.UploadId + ".rkmodule");
            if (!File.Exists(path)) return Problem("module-package-upload-not-found", 404);
            var candidate = await InstalledModuleInstaller.InspectAsync(context.ContentRootPath, context.Configuration,
                context.Environment, plan.SourceId, path, plan.ReleaseId, now, takeHostLock: false, cancellationToken);
            if (candidate.Manifest.ModuleId != plan.ModuleId || candidate.Manifest.Version != plan.Version
                || candidate.Manifest.PublisherId != plan.PublisherId || candidate.ArchiveSha256 != plan.ArtifactSha256
                || candidate.ManifestSha256 != plan.ManifestSha256)
                return Problem("module-package-plan-target-changed", 409);
            var previous = InstalledModuleStore.Read(context.ContentRootPath)
                .SingleOrDefault(module => module.ModuleId == plan.ModuleId);
            var hosts = http.RequestServices.GetService<ModuleHostSupervisor>();
            var modules = http.RequestServices.GetService<RelaxKonOS.Server.Startup.ServerModules>();
            if (previous is not null && previous.Runtime != candidate.Manifest.Runtime)
                return Problem("module-package-runtime-changed", 409);
            // A frozen plan may grant first code consent to the exact archive installed offline.
            // That case still requires startup verification and must not enter the online update path.
            var awaitingFirstConsent = previous is { Runtime: "module-host", Quarantined: false }
                && previous.ArtifactSha256 == candidate.ArchiveSha256
                && hosts?.Exists(plan.ModuleId) != true
                && ModuleTrustStore.Read(context.ContentRootPath, previous) is null;
            var live = !awaitingFirstConsent && previous is { Runtime: "module-host" }
                && modules?.IsEnabled(plan.ModuleId) == true;
            switch (live)
            {
                case true when (hosts?.Exists(plan.ModuleId) != true || previous!.Quarantined):
                    return Problem("module-host-not-available-for-update", 409);
                case true when previous!.ArtifactSha256 != candidate.ArchiveSha256:
                {
                    var inventory = await modules!.DescribeAsync(http.RequestServices, context, cancellationToken);
                    var target = inventory.Single(module => module.Id == plan.ModuleId);
                    if (!target.DesiredEnabled || target.RecoveryState != "none")
                        return Problem("module-host-not-available-for-update", 409);
                    if (target.RequiredBy.Count > 0 || !previous.Requires.ToHashSet(StringComparer.Ordinal)
                            .SetEquals(candidate.Manifest.Dependencies.Select(dependency => dependency.ModuleId)))
                        return Problem("module-dependency-blocked", 409);
                    var staged = await InstalledModuleInstaller.InstallFromAcceptedCatalogAsync(context.ContentRootPath,
                        context.Configuration, context.Environment, plan.SourceId, path, plan.ReleaseId, now, cancellationToken,
                        activate: false);
                    if (staged.ArtifactSha256 != plan.ArtifactSha256 || staged.ManifestSha256 != plan.ManifestSha256)
                        return Problem("module-package-plan-target-changed", 409);
                    var update = ModulePackageOperationStore.Record(context.ContentRootPath, "update", staged, previous.Version, now, online: true);
                    string? problem;
                    try
                    {
                        ModulePackagePlanStore.MarkApplied(context.ContentRootPath, plan.PlanId, update.OperationId, now);
                        ModuleTrustStore.Set(context.ContentRootPath, staged, actor, trusted: true, preserve: previous);
                        problem = await hosts!.ReplaceAsync(previous, staged,
                            () =>
                            {
                                var serviceId = ModuleManagementStore.ReadRecoveryReport(context.ContentRootPath).ServiceId;
                                var catalogs = ModulePackageCatalogStore.Read(context.ContentRootPath, serviceId);
                                ModulePackageCatalogStore.EnsureNotRevoked(catalogs, staged.ReleaseId, staged.ArtifactSha256);
                                InstalledModuleInstaller.Activate(context.ContentRootPath, staged);
                            }, CancellationToken.None);
                    }
                    catch (Exception error) when (error is ModulePackageException or IOException or UnauthorizedAccessException)
                    {
                        problem = error is ModulePackageException package ? package.ProblemCode : "module-host-update-failed";
                    }
                    var management = http.RequestServices.GetService<ModuleManagementStore>();
                    ModulePackageOperationStore.Update(context.ContentRootPath, update.OperationId,
                        problem is null ? ModulePackageOperationState.Succeeded : ModulePackageOperationState.Failed,
                        problem, management?.ProcessGeneration, DateTimeOffset.UtcNow);
                    try { File.Delete(path); } catch (IOException) { }
                    var current = InstalledModuleStore.Read(context.ContentRootPath).SingleOrDefault(module => module.ModuleId == staged.ModuleId);
                    return Results.Ok(new ServerModulePackageInstallResultDto(update.OperationId, InstalledDto(context.ContentRootPath, staged, current)));
                }
            }

            var record = await InstalledModuleInstaller.InstallFromAcceptedCatalogAsync(context.ContentRootPath,
                context.Configuration, context.Environment, plan.SourceId, path, plan.ReleaseId, now, cancellationToken);
            if (record.Runtime == "module-host" && (!live || ModuleTrustStore.Read(context.ContentRootPath, record)?.Trusted != true))
                ModuleTrustStore.Set(context.ContentRootPath, record, actor, trusted: true);
            var action = previous is not null && previous.Version != record.Version ? "update" : "install";
            var operation = ModulePackageOperationStore.Record(context.ContentRootPath, action, record, previous?.Version, now, online: live);
            if (live)
                ModulePackageOperationStore.Update(context.ContentRootPath, operation.OperationId, ModulePackageOperationState.Succeeded,
                    null, http.RequestServices.GetService<ModuleManagementStore>()?.ProcessGeneration, DateTimeOffset.UtcNow);
            ModulePackagePlanStore.MarkApplied(context.ContentRootPath, plan.PlanId, operation.OperationId, now);
            try { File.Delete(path); } catch (IOException) { }
            return Results.Ok(new ServerModulePackageInstallResultDto(operation.OperationId, InstalledDto(context.ContentRootPath, record, record)));
        })).AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        group.MapPost(ServerModuleManagementRoutes.PackageRollback, async (ServerModulePackageRollbackRequest request,
            ServerModuleContext context, HttpContext http, CancellationToken cancellationToken) => await Respond(async () =>
        {
            if (!ModulePackageHostConfiguration.Identifier(request.ModuleId) || !Version(request.Version))
                return Problem("module-package-rollback-request-invalid", 400);
            EnsurePackageMutationAllowed(http.RequestServices.GetRequiredService<ModuleManagementStore>(), request.ModuleId);
            var current = InstalledModuleStore.Read(context.ContentRootPath).SingleOrDefault(module => module.ModuleId == request.ModuleId);
            if (current is null) return Problem("module-package-installed-module-not-found", 404);
            if (current.Runtime == "module-host" && http.RequestServices.GetService<RelaxKonOS.Server.Startup.ServerModules>()?.IsEnabled(request.ModuleId) == true)
                return Problem("module-host-rollback-plan-required", 409);
            var record = await InstalledModuleInstaller.RollbackAsync(context.ContentRootPath, context.Configuration, request.ModuleId,
                request.Version, cancellationToken);
            var operation = ModulePackageOperationStore.Record(context.ContentRootPath, "rollback", record,
                current.Version, DateTimeOffset.UtcNow);
            return Results.Ok(new ServerModulePackageInstallResultDto(operation.OperationId, InstalledDto(context.ContentRootPath, record, record)));
        })).AddEndpointFilter(SerializePackageMutationAsync).RequireAuthorization(ManagePolicy);
        return app;
    }

    internal static void EnsurePackageMutationAllowed(ModuleManagementStore management, string moduleId)
    {
        if (management.CaptureInventory().PendingOperations.ContainsKey(moduleId))
            throw new ModuleManagementException("module-operation-in-progress");
    }

    internal static async ValueTask<object?> SerializePackageMutationAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        await PackageMutation.WaitAsync(context.HttpContext.RequestAborted);
        try { return await next(context); }
        finally { PackageMutation.Release(); }
    }

    private static bool Version(string? value) => System.Version.TryParse(value, out var parsed)
        && parsed.Build >= 0 && parsed.Revision == -1 && parsed.ToString(3) == value;

    private static ServerModulePackagePlanDto PlanDto(ModulePackagePlan plan) =>
        new(plan.PlanId, plan.SourceId, plan.ReleaseId, plan.ModuleId, plan.Version, plan.PublisherId,
            plan.ArtifactSha256, plan.ManifestSha256, plan.ExpiresAt, plan.AppliedOperationId, plan.Runtime,
            plan.Privileges.Select(DeclarationDto).ToArray(), plan.Ui.Name, plan.Ui.Summary);

    private static ServerModulePrivilegeDeclarationDto DeclarationDto(ModulePackageCapability capability) =>
        new(capability.Kind, capability.Platforms, ModuleCapabilityPolicy.Describe(capability),
            ModuleCapabilityPolicy.IsExecutable(capability.Kind));

    private static ServerInstalledModuleDto InstalledDto(string contentRoot, InstalledModuleRecord module, InstalledModuleRecord? current) =>
        new(module.ModuleId, module.Version, module.ReleaseId, module.SourceId, module.PublisherId, module.ArtifactSha256,
            module.ManifestSha256, module.PackagePath, module.EntryAssembly, module.EntryType, module.Capabilities,
            module.Requires, InstalledModuleStore.ReadDependencyRanges(contentRoot, module), module.InstalledAt,
            current is not null && current.ModuleId == module.ModuleId && current.Version == module.Version
                && current.ArtifactSha256 == module.ArtifactSha256,
            module.Quarantined);

    private static ServerPackageOperationDto OperationDto(ModulePackageOperation operation) =>
        new(operation.OperationId, operation.Action, operation.ModuleId, operation.Version, operation.ReleaseId,
            operation.ArtifactSha256, operation.PreviousVersion, operation.State, operation.ProblemCode,
            operation.CreatedAt, operation.UpdatedAt, operation.ProcessGeneration);

    internal static bool CanManage(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true
        && (user.HasClaim("role", "controller") || user.HasClaim(ClaimTypes.Role, "controller"));
    internal static ServerModuleDto ForActor(ServerModuleDto module, ClaimsPrincipal actor) => CanManage(actor) ? module :
        module with { AllowedActions = Enum.GetValues<ServerModuleAction>().Select(action =>
            new ServerModuleActionAdmission(action, false, [new ServerModuleBlocker("module-forbidden")])).ToArray() };
    private static string Actor(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? user.FindFirstValue("sub") ?? throw new ModuleManagementException("module-forbidden", 403);
    private static async Task<IResult> Respond(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (ModuleManagementException exception) { return Problem(exception.Code, exception.Status); }
        catch (ModulePackageException exception) { return Problem(exception.ProblemCode,
            exception.ProblemCode is "module-package-plan-forbidden" ? 403
                : exception.ProblemCode is "module-package-plan-not-found" ? 404
                : exception.ProblemCode is "module-package-plan-expired" or "module-package-plan-already-applied"
                    or "module-package-execution-contract" or InstalledModuleInstaller.MissingDatabaseRuntimeFiles ? 409
                : exception.ProblemCode is "module-package-source-invalid" ? 400
                : exception.ProblemCode is "module-package-source-unconfigured" or "module-package-source-not-accepted" ? 404 : 503); }
        catch (Exception exception) when (exception is IOException or System.UnauthorizedAccessException)
        { return Problem("module-state-unavailable", 503); }
    }
    private static bool HopByHop(string name) => name is "Connection" or "Keep-Alive" or "Proxy-Authenticate"
        or "Proxy-Authorization" or "TE" or "Trailer" or "Transfer-Encoding" or "Upgrade";

    private static IResult Problem(string code, int status) => Results.Problem(statusCode: status,
        type: "https://relaxkonos.app/problems/" + code, title: code,
        extensions: new Dictionary<string, object?> { ["problemCode"] = code });
}
