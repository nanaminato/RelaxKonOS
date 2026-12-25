using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed partial class LocalDockerInventoryReader
{
    // Use the same pinned local connection throughout. No daemon export is
    // redirected to a server path or exposed before confirming the config hash.
    internal async Task<DockerImageImport?> ExportImageAsync(DockerReadGrant grant, string imageId, CancellationToken ct)
    {
        if (!DockerImageRemoval.FullId(imageId) || await EngineIdAsync(grant, ct) != grant.EngineId)
            throw new UnauthorizedAccessException();
        using var doc = await OptionalInspectAsync($"images/{imageId}/json", ct);
        if (doc == null) return null;
        if (Text(doc.RootElement, "Id") != imageId) throw Changed();
        var config = Field(doc.RootElement, "Config");
        if (config.ValueKind != JsonValueKind.Object) throw Invalid();
        CheckCreationOwner(config);
        using var response = await http.GetAsync($"images/{imageId}/get", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) throw Changed();
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        const int limit = DockerImportArchive.MaxBytes;
        if (response.Content.Headers.ContentLength > limit) throw new DockerReadException("docker.archive_unsupported");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct)) != 0)
        {
            if (buffer.Length + n > limit) throw new DockerReadException("docker.archive_unsupported");
            buffer.Write(chunk, 0, n);
        }
        var export = DockerImportArchive.Read(buffer.ToArray(), imageId, CheckCreationOwner)
            ?? throw new DockerReadException("docker.archive_unsupported");
        return new(imageId, Convert.ToBase64String(export.Payload));
    }
}
