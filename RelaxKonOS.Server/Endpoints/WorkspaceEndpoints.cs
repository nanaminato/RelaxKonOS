using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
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
    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(WorkspaceApiRoutes.Environment, (Guid id, HttpContext http, IWorkspaceRepository workspaces, WorkspaceEnvironmentService environment) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var workspace = FindAuthorizedWorkspace(id, http.User, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(environment.Read(workspace)); }
            catch (SettingsException error) { return EnvironmentProblem(error); }
        }).RequireAuthorization().WithTags("Workspace");
        app.MapPut(WorkspaceApiRoutes.Environment, (Guid id, RelaxKonOS.Protocol.Settings.WorkspaceEnvironmentUpdate request,
            HttpContext http, IWorkspaceRepository workspaces, WorkspaceEnvironmentService environment) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var workspace = FindAuthorizedWorkspace(id, http.User, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(environment.Save(workspace, request)); }
            catch (SettingsException error) { return EnvironmentProblem(error); }
        }).RequireAuthorization().WithTags("Workspace");
        app.MapGet(WorkspaceApiRoutes.TerminalSettings, (Guid id, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(ReadTerminalSettings(registry, workspace)); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
        }).RequireAuthorization().WithTags("Workspace");

        app.MapPut(WorkspaceApiRoutes.TerminalSettings, (Guid id, TerminalSettingsDto request, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null)
                return Results.NotFound();

            if (!TryNormalize(request, out var normalized))
                return Results.BadRequest(new { message = "Invalid terminal appearance settings." });

            WriteTerminalSettings(registry, workspace, normalized, workspace.UserId.ToString("D"));
            return Results.Ok(normalized);
        }).RequireAuthorization().WithTags("Workspace");

        // Workspace preference snapshots and conditional writes share the independent domain service.
        app.MapGet(WorkspaceApiRoutes.Preferences, (Guid id, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IWorkspaceSettingsService preferencesService) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(preferencesService.Read(workspace)); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
        }).RequireAuthorization().WithTags("Workspace");

        app.MapPut(WorkspaceApiRoutes.Preferences, async (Guid id, WorkspacePreferencesDto request, ClaimsPrincipal principal,
            IWorkspaceRepository workspaces, IWorkspaceSettingsService preferencesService, WorkspaceWallpaperStore wallpapers,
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
            string previousKey;
            try { previousKey = preferencesService.Read(workspace).WallpaperKey; }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
            var saved = preferencesService.Save(workspace, normalized, workspace.UserId.ToString("D"));
            if (saved is null) return Results.Problem(statusCode: 409, title: "settings.revision_conflict");
            // Switching back to a preset must not leave the previously selected private image
            // on disk indefinitely. Cleanup is best-effort: the updated preference remains valid
            // even if a transient filesystem error delays removal.
            if (TryGetCustomWallpaperId(previousKey, out var previousId)
                && !string.Equals(previousKey, normalized.WallpaperKey, StringComparison.OrdinalIgnoreCase))
            {
                try { await wallpapers.DeleteAsync(id, previousId); }
                catch { /* best-effort orphan cleanup */ }
            }
            return Results.Ok(saved);
        }).RequireAuthorization().WithTags("Workspace");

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
                WorkspacePreferencesDto? saved;
                var previousKey = currentPreferences.WallpaperKey;
                try
                {
                    var updated = currentPreferences with { WallpaperKey = WorkspacePreferencesDto.CustomWallpaperPrefix + stored.Id };
                    saved = preferencesService.Save(workspace, updated, workspace.UserId.ToString("D"));
                    if (saved is null)
                    {
                        await wallpapers.DeleteAsync(id, stored.Id);
                        return Results.Problem(statusCode: 409, title: "settings.revision_conflict");
                    }
                }
                catch
                {
                    // The blob has no registry reference until the cached write is accepted.
                    // Delete it on every persistence failure so retries do not leak files.
                    try { await wallpapers.DeleteAsync(id, stored.Id); }
                    catch { /* best-effort cleanup; preserve the database failure */ }
                    throw;
                }

                if (TryGetCustomWallpaperId(previousKey, out var previousId))
                {
                    try { await wallpapers.DeleteAsync(id, previousId); }
                    catch { /* best-effort orphan cleanup */ }
                }
                return Results.Ok(saved);
            }
            catch (InvalidWallpaperException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
        }).RequireAuthorization().WithTags("Workspace");

        app.MapGet(WorkspaceApiRoutes.WallpaperContent, (Guid id, string blobId, ClaimsPrincipal principal,
            IWorkspaceRepository workspaces, IWorkspaceSettingsService preferencesService, WorkspaceWallpaperStore wallpapers) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            // A blob is readable only while it is the Workspace's selected image. This prevents
            // stale/orphaned ids from acting as a file-access capability.
            if (workspace is null || !TryGetCustomWallpaperId(preferencesService.Read(workspace).WallpaperKey, out var currentId)
                || !string.Equals(currentId, blobId, StringComparison.OrdinalIgnoreCase))
                return Results.NotFound();
            var resource = wallpapers.OpenRead(id, blobId);
            return resource is null ? Results.NotFound() : Results.File(resource.Value.Stream, resource.Value.ContentType);
        }).RequireAuthorization().WithTags("Workspace");

        app.MapGet(WorkspaceApiRoutes.WindowLayouts, (Guid id, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(ReadWindowLayouts(registry, workspace)); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
        }).RequireAuthorization().WithTags("Workspace");

        app.MapPut(WorkspaceApiRoutes.WindowLayouts, (Guid id, WorkspaceWindowLayoutDto request, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = FindAuthorizedWorkspace(id, principal, workspaces);
            if (workspace is null)
                return Results.NotFound();
            if (!TryNormalize(request, out var layouts))
                return Results.BadRequest(new { message = "Invalid workspace window layouts." });

            WriteWindowLayouts(registry, workspace, layouts, workspace.UserId.ToString("D"));
            return Results.Ok(layouts);
        }).RequireAuthorization().WithTags("Workspace");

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

    private static TerminalSettingsDto ReadTerminalSettings(IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace)
    {
        var value = WorkspaceConfigurationRegistry.Read<TerminalSettingsDto>(registry, workspace, WorkspaceConfigurationRegistry.TerminalPath);
        if (TryNormalize(value, out var normalized)) return normalized;
        throw new InvalidDataException("Invalid workspace settings.");
    }

    private static void WriteTerminalSettings(IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace, TerminalSettingsDto settings, string updatedBy) =>
        WorkspaceConfigurationRegistry.Write(registry, workspace, WorkspaceConfigurationRegistry.TerminalPath, settings, updatedBy);

    private static WorkspaceWindowLayoutDto ReadWindowLayouts(IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace)
    {
        var value = WorkspaceConfigurationRegistry.Read<WorkspaceWindowLayoutDto>(registry, workspace, WorkspaceConfigurationRegistry.WindowManagerPath);
        if (TryNormalize(value, out var normalized)) return normalized;
        throw new InvalidDataException("Invalid workspace settings.");
    }

    private static void WriteWindowLayouts(IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace, WorkspaceWindowLayoutDto layouts, string updatedBy) =>
        WorkspaceConfigurationRegistry.Write(registry, workspace, WorkspaceConfigurationRegistry.WindowManagerPath, layouts, updatedBy);

    private static bool IsHexColor(string? color) => color is { Length: 7 }
        && color[0] == '#'
        && color[1..].All(Uri.IsHexDigit);

    public static bool TryNormalize(WorkspaceWindowLayoutDto request, out WorkspaceWindowLayoutDto layouts)
    {
        layouts = WorkspaceWindowLayoutDto.Default;
        var source = request.Windows ?? Array.Empty<WindowSizeDto>();
        if (source.Count > 128)
            return false;

        var normalized = new Dictionary<string, WindowSizeDto>(StringComparer.Ordinal);
        foreach (var entry in source)
        {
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
