using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

internal static class WorktreeHttpChecks
{
    internal static async Task RunAsync(string root, string sub, ClaimsPrincipal principal,
        IGitRepositoryService git, GitWorktreeResolver resolver, GitWorktreeAuthorization auth,
        IGitFavoriteStore favorites, Action<bool, string> check)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(git);
        builder.Services.AddSingleton(resolver);
        builder.Services.AddSingleton(auth);
        builder.Services.AddSingleton(favorites);
        builder.Services.AddScoped<GitTextEditor>();
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = principal;
            await next();
        });
        app.UseAuthorization();
        app.MapGitEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var json = RelaxKonOsJsonOptions.Default;
        using var resolved = await client.PostAsJsonAsync(GitApiRoutes.ResolveWorktree, new GitResolveWorktreeRequest(sub), json);
        resolved.EnsureSuccessStatusCode();
        var tree = (await resolved.Content.ReadFromJsonAsync<GitResolveResult>(json))!.Worktree!;
        string Route(string pattern) => pattern.Replace("{id}", tree.WorktreeRef);
        check(tree.RootPath == root && (await client.GetFromJsonAsync<GitFavoriteDto[]>(GitApiRoutes.Favorites, json))!.Length == 0,
            "HTTP opens a subdirectory at the worktree root without creating a favorite");
        check((await client.GetAsync(GitApiRoutes.Status.Replace("{id}", Guid.NewGuid().ToString()))).StatusCode == HttpStatusCode.NotFound
            && (await client.GetAsync($"/{RelaxKonOsEndpoints.ApiVersionPrefix}/git/repositories")).StatusCode == HttpStatusCode.NotFound,
            "HTTP rejects old registration identifiers and routes");
        using var created = await client.PostAsJsonAsync(GitApiRoutes.Favorites, new AddGitFavoriteRequest(tree.WorktreeRef, "test"), json);
        created.EnsureSuccessStatusCode();
        var favorite = (await created.Content.ReadFromJsonAsync<GitFavoriteDto>(json))!;
        using var removed = await client.DeleteAsync(GitApiRoutes.Favorite.Replace("{favoriteId}", favorite.FavoriteId)
            + "?revision=" + favorite.Revision);
        check(removed.StatusCode == HttpStatusCode.NoContent, "HTTP removes only the favorite");
        await File.WriteAllTextAsync(Path.Combine(root, "http-file.txt"), "fixture");
        using var stage = await client.PostAsJsonAsync(Route(GitApiRoutes.Stage), new GitStageRequest(["http-file.txt"]), json);
        stage.EnsureSuccessStatusCode();
        var status = await client.GetFromJsonAsync<GitStatusDto>(Route(GitApiRoutes.Status), json);
        check((await stage.Content.ReadFromJsonAsync<GitOperationResult>(json))!.Success
            && status!.Staged.Any(x => x.Path == "http-file.txt"), "HTTP stages and reads through the original reference after unfavoriting");
    }
}
