using System.Net.Http.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ImageMirrors;

namespace RelaxKonOS.Client.Apps.Docker;

/// <summary>JWT client for the Docker Manager's image-mirror configuration.</summary>
public sealed class DockerImageMirrorClient(HttpClient http, IAuthSession session) : IServerDockerImageMirrors
{
    private static readonly string Target = ImageMirrorApiRoutes.Target.Replace("{target}", "docker");

    public Task<IReadOnlyList<ImageMirrorDto>> ListAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<ImageMirrorDto>>(HttpMethod.Get, Target, null, cancellationToken, async (response, ct) =>
            await response.Content.ReadFromJsonAsync<IReadOnlyList<ImageMirrorDto>>(RelaxKonOsJsonOptions.Default, ct) ?? []);

    public Task<ImageMirrorDto> CreateAsync(CreateImageMirrorRequest body, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, Target, body, cancellationToken, async (response, ct) =>
            await response.Content.ReadFromJsonAsync<ImageMirrorDto>(RelaxKonOsJsonOptions.Default, ct)
                ?? throw new InvalidOperationException("docker.error.empty_response"));

    public Task SelectAsync(Guid? mirrorId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, ImageMirrorApiRoutes.Selection.Replace("{target}", "docker"),
            new SelectImageMirrorRequest(mirrorId), cancellationToken, (_, _) => Task.FromResult(true));

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, ImageMirrorApiRoutes.Mirror.Replace("{target}", "docker").Replace("{id}", id.ToString("D")),
            null, cancellationToken, (_, _) => Task.FromResult(true));

    private Task<T> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken ct,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read) =>
        new WorkspaceRequest.Window(session).SendOnceAsync(http, method, route, body, null, ct,
            "docker.error.not_signed_in", async (response, token) =>
            {
                response.EnsureSuccessStatusCode();
                return await read(response, token);
            }, requireControl: false);
}
