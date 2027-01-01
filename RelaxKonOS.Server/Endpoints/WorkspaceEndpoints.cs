using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Registry;
using static RelaxKonOS.Server.Settings.WorkspacePreferencesValidator;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Server.Registry;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>Workspace-scoped presentation settings endpoints.</summary>
public static class WorkspaceEndpoints
{
    internal const string ReadPolicy = "WorkspaceSettingsRead";
    internal const string ManagePolicy = "WorkspaceSettingsManage";

    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(WorkspaceApiRoutes.Environment, (Guid id, HttpContext http, IWorkspaceRepository workspaces, WorkspaceEnvironmentService environment) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var workspace = FindAuthorizedWorkspace(id, http.User, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(environment.Read(workspace)); }
            catch (SettingsException error) { return EnvironmentProblem(error); }
        }).RequireSettingsAccess(WorkspaceEndpoints.ReadPolicy).WithTags("Workspace");
        app.MapPut(WorkspaceApiRoutes.Environment, (Guid id, RelaxKonOS.Protocol.Settings.WorkspaceEnvironmentUpdate request,
            HttpContext http, IWorkspaceRepository workspaces, WorkspaceEnvironmentService environment) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var workspace = FindAuthorizedWorkspace(id, http.User, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(environment.Save(SettingsAccess.From(http).RequireControl, workspace, request)); }
            catch (SettingsException error) { return EnvironmentProblem(error); }
        }).RequireSettingsAccess(WorkspaceEndpoints.ManagePolicy).WithTags("Workspace");
        app.MapGet(WorkspaceApiRoutes.TerminalSettings, (Guid id, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            return workspace is null ? Results.NotFound() : ReadRoot<TerminalSettingsDto>(registry, workspace,
                WorkspaceConfigurationRegistry.TerminalPath, TryNormalize);
        }).RequireSettingsAccess(WorkspaceEndpoints.ReadPolicy).WithTags("Workspace");

        app.MapPut(WorkspaceApiRoutes.TerminalSettings, (Guid id, WorkspaceSettingsUpdate<TerminalSettingsDto> request,
            HttpContext context, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            return workspace is null ? Results.NotFound() : SaveRoot(SettingsAccess.From(context).RequireControl, registry, workspace,
                WorkspaceConfigurationRegistry.TerminalPath, request, TryNormalize);
        }).RequireSettingsAccess(WorkspaceEndpoints.ManagePolicy).WithTags("Workspace");

        // Workspace preference snapshots and conditional writes share the independent domain service.
        app.MapGet(WorkspaceApiRoutes.Preferences, (Guid id, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IWorkspaceSettingsService preferencesService) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(preferencesService.Read(workspace)); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
        }).RequireSettingsAccess(WorkspaceEndpoints.ReadPolicy).WithTags("Workspace");

        app.MapPut(WorkspaceApiRoutes.Preferences, (Guid id, WorkspacePreferencesDto request, HttpContext context, ClaimsPrincipal principal,
            IWorkspaceRepository workspaces, IWorkspaceSettingsService preferencesService,
            IEventLogger events) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null)
                return Results.NotFound();

            if (!WorkspacePreferencesValidator.TryNormalize(request, out var normalized, out var invalidField))
            {
                events.Write(new ObservabilityEvent(ObservabilityEventCatalog.InputRejected, ObservabilitySeverity.Warning, ObservabilityOutcome.Failed,
                    "server", $"Workspace preference validation rejected field: {invalidField}.", "settings.invalid_preferences"));
                return Results.Problem(statusCode: 400, title: "settings.invalid_preferences",
                    extensions: new Dictionary<string, object?> { ["invalidField"] = invalidField });
            }

            switch (request.Revision)
            {
                case null:
                    return Results.Problem(statusCode: 428, title: "settings.revision_required");
                case < 0:
                    return Results.Problem(statusCode: 400, title: "settings.invalid_revision");
            }

            normalized.Revision = request.Revision;
            try { _ = preferencesService.Read(workspace); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
            var saved = preferencesService.Save(SettingsAccess.From(context).RequireControl, workspace, normalized, workspace.UserId.ToString("D"));
            if (saved is null) return Results.Problem(statusCode: 409, title: "settings.revision_conflict");
            return Results.Ok(saved);
        }).RequireSettingsAccess(WorkspaceEndpoints.ManagePolicy).WithTags("Workspace");

        // 图片壁纸属于 Workspace 托管资源，不读取或修改宿主机桌面壁纸。上传成功后原子地更新
        // WallpaperKey，避免客户端在图片尚未同步时引用一个不存在的 blob。
        app.MapPost(WorkspaceApiRoutes.Wallpaper, async (Guid id, HttpContext context, ClaimsPrincipal principal,
            IWorkspaceRepository workspaces, IWorkspaceSettingsService preferencesService, WorkspaceWallpaperStore wallpapers) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null) return Results.NotFound();
            if (!context.Request.HasFormContentType)
                return Results.BadRequest(new { message = "Wallpaper upload must be multipart/form-data." });

            if (!context.Request.Headers.TryGetValue("If-Match", out var values))
                return Results.Problem(statusCode: 428, title: "settings.revision_required");
            if (values.Count != 1 || values[0] is not { Length: >= 3 } tag || tag[0] != '"' || tag[^1] != '"'
                || !long.TryParse(tag.AsSpan(1, tag.Length - 2), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var expected))
                return Results.Problem(statusCode: 400, title: "settings.invalid_revision");

            WorkspacePreferencesDto currentPreferences;
            try { currentPreferences = preferencesService.Read(workspace); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
            if (currentPreferences.Revision != expected)
                return Results.Problem(statusCode: 409, title: "settings.revision_conflict");

            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var file = form.Files.FirstOrDefault();
            if (file is null)
                return Results.BadRequest(new { message = "No wallpaper image was provided." });
            try
            {
                var stored = await wallpapers.SaveAsync(id, file, context.RequestAborted);
                var updated = currentPreferences with { WallpaperKey = WorkspacePreferencesDto.CustomWallpaperPrefix + stored.Id };
                // A thrown notification may follow acceptance. Only a definite CAS rejection
                // proves this newly allocated blob was never published.
                void AuthorizePublication()
                {
                    try { SettingsAccess.From(context).RequireControl(); }
                    catch
                    {
                        wallpapers.TryRemove(id, stored.Id);
                        throw;
                    }
                }
                var saved = preferencesService.Save(AuthorizePublication, workspace, updated, workspace.UserId.ToString("D"));
                if (saved is not null) return Results.Ok(saved);
                wallpapers.TryRemove(id, stored.Id);
                return Results.Problem(statusCode: 409, title: "settings.revision_conflict");
            }
            catch (InvalidWallpaperException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
        }).RequireSettingsAccess(WorkspaceEndpoints.ManagePolicy).WithTags("Workspace");

        app.MapGet(WorkspaceApiRoutes.WallpaperContent, (Guid id, string blobId, HttpContext context, ClaimsPrincipal principal,
            IWorkspaceRepository workspaces, IWorkspaceSettingsService preferencesService, WorkspaceWallpaperStore wallpapers) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            // A blob is readable only while it is the Workspace's selected image. This prevents
            // stale/orphaned ids from acting as a file-access capability.
            if (workspace is null || !TryGetCustomWallpaperId(preferencesService.Read(workspace).WallpaperKey, out var currentId)
                || !string.Equals(currentId, blobId, StringComparison.OrdinalIgnoreCase))
                return Results.NotFound();
            var resource = wallpapers.OpenRead(id, blobId);
            if (resource is null) return Results.NotFound();
            // The final settings check can replace the file result before ASP.NET executes it.
            context.Response.RegisterForDispose(resource.Value.Stream);
            return Results.File(resource.Value.Stream, resource.Value.ContentType);
        }).RequireSettingsAccess(WorkspaceEndpoints.ReadPolicy).WithTags("Workspace");

        app.MapGet(WorkspaceApiRoutes.WindowLayouts, (Guid id, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            return workspace is null ? Results.NotFound() : ReadRoot<WorkspaceWindowLayoutDto>(registry, workspace,
                WorkspaceConfigurationRegistry.WindowManagerPath, TryNormalize);
        }).RequireSettingsAccess(WorkspaceEndpoints.ReadPolicy).WithTags("Workspace");

        app.MapPut(WorkspaceApiRoutes.WindowLayouts, (Guid id, WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto> request,
            HttpContext context, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            return workspace is null ? Results.NotFound() : SaveRoot(SettingsAccess.From(context).RequireControl, registry, workspace,
                WorkspaceConfigurationRegistry.WindowManagerPath, request, TryNormalize);
        }).RequireSettingsAccess(WorkspaceEndpoints.ManagePolicy).WithTags("Workspace");

        return app;
    }

    private static IResult EnvironmentProblem(SettingsException error) => Results.Problem(statusCode: error.StatusCode,
        title: error.Code, extensions: new Dictionary<string, object?> { ["problemCode"] = error.Code });

    private static RelaxKonOS.Server.Domain.Workspace? FindAuthorizedWorkspace(
        Guid workspaceId, ClaimsPrincipal principal, IWorkspaceRepository workspaces)
    {
        var userText = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                       ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(userText, out var userId)
               && workspaces.FindById(workspaceId) is { } workspace
               && workspace.UserId == userId
               && RelaxKonOS.Server.Stateless.BusinessRemovalScope.From(principal)?.WorkspaceId == workspaceId
            ? workspace
            : null;
    }

    public static bool TryNormalize(TerminalSettingsDto request, out TerminalSettingsDto settings)
    {
        settings = TerminalSettingsDto.Default;
        var fontFamily = request.FontFamily?.Trim();
        var scheme = request.ColorScheme?.Trim();
        // A missing backend (a document saved before the field existed) means the built-in control;
        // an unknown token is refused so a typo cannot silently pin the workspace to a fallback.
        if (string.IsNullOrWhiteSpace(fontFamily) || fontFamily.Length > 128
            || string.IsNullOrWhiteSpace(scheme) || scheme.Length > 64
            || !double.IsFinite(request.FontSize)
            || request.FontSize is < 8 or > 40
            || request.ScrollbackLines is < 0 or > 100000
            || request.CursorStyle is not ("block" or "underline" or "bar")
            || !TerminalBackends.TryNormalize(request.Backend, out var backend)
            || !IsHexColor(request.BackgroundColor) || !IsHexColor(request.ForegroundColor) || !IsHexColor(request.CursorColor))
            return false;

        settings = new TerminalSettingsDto(
            fontFamily, request.FontSize, scheme,
            request.BackgroundColor.ToUpperInvariant(),
            request.ForegroundColor.ToUpperInvariant(),
            request.CursorColor.ToUpperInvariant(),
            backend, request.ScrollbackLines, request.CursorStyle, request.CursorBlink);
        return true;
    }

    private delegate bool Normalize<T>(T value, out T normalized);

    private static IResult ReadRoot<T>(IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace,
        string path, Normalize<T> normalize) where T : class
    {
        var entry = RegistrySettingsReader.Read(registry, workspace.UserId, RegistryScope.Workspace, workspace.Id, path);
        if (entry is null || JsonSerializer.Deserialize<T>(entry.ValueJson, RelaxKonOsJsonOptions.Default) is not { } value
            || !normalize(value, out var normalized))
            return Results.Problem(statusCode: 409, title: "settings.invalid_document");
        return Results.Ok(new WorkspaceSettingsSnapshot<T>(normalized, entry.Revision, entry.AppliedRevision));
    }

    private static IResult SaveRoot<T>(Action requireControl, IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace,
        string path, WorkspaceSettingsUpdate<T> request, Normalize<T> normalize) where T : class
    {
        if (request.ExpectedRevision is not { } revision)
            return Results.Problem(statusCode: 428, title: "settings.revision_required");
        if (revision < 0) return Results.Problem(statusCode: 400, title: "settings.invalid_revision");
        if (request.Value is null || !normalize(request.Value, out var normalized))
            return Results.Problem(statusCode: 400, title: "settings.invalid_document");
        var entry = RegistrySettingsReader.Read(registry, workspace.UserId, RegistryScope.Workspace, workspace.Id, path);
        if (entry is null) return Results.Problem(statusCode: 409, title: "settings.invalid_document");
        entry.ValueJson = JsonSerializer.Serialize(normalized, RelaxKonOsJsonOptions.Default);
        entry.DesiredUpdatedBy = workspace.UserId.ToString("D");
        entry.DesiredUpdatedAt = DateTimeOffset.UtcNow;
        var saved = registry.CompareExchange(requireControl, entry, revision);
        return saved is null ? Results.Problem(statusCode: 409, title: "settings.revision_conflict")
            : Results.Ok(new WorkspaceSettingsSnapshot<T>(normalized, saved.Revision, saved.AppliedRevision));
    }

    private static bool IsHexColor(string? color) => color is { Length: 7 }
        && color[0] == '#'
        && color[1..].All(Uri.IsHexDigit);

    public static bool TryNormalize(WorkspaceWindowLayoutDto request, out WorkspaceWindowLayoutDto layouts)
    {
        layouts = WorkspaceWindowLayoutDto.Default;
        var source = request.Windows;
        if (source is null || source.Count > 128)
            return false;

        var normalized = new Dictionary<string, WindowSizeDto>(StringComparer.Ordinal);
        foreach (var entry in source)
        {
            if (entry is null) return false;
            var key = entry.Key?.Trim();
            if (string.IsNullOrWhiteSpace(key) || key.Length > 256
                || !double.IsFinite(entry.Width) || !double.IsFinite(entry.Height)
                || entry.Width is < 240 or > 3840 || entry.Height is < 160 or > 2160)
                return false;
            normalized[key] = new WindowSizeDto(key, Math.Round(entry.Width), Math.Round(entry.Height));
        }

        layouts = new WorkspaceWindowLayoutDto(normalized.Values.ToList());
        return true;
    }
}
