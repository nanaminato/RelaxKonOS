using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

// The renderer receives only pinned bytes. No source directory, session secrets or inherited environment.
internal interface IComposePreviewRenderer
{
    Task<ComposeRenderResult> RenderAsync(string project, IReadOnlyList<ComposeSourceInput> inputs,
        IReadOnlyList<string> profiles, CancellationToken ct);
}

internal sealed record ComposeRenderResult(string Version, ReadOnlyMemory<byte> Json, bool HasWarnings);
internal sealed record ComposeServiceImpact(string Service, string Change, int ExistingContainers,
    int NamedMounts, int PublishedPorts);
internal sealed record ComposePreview(string? ReviewId, DateTimeOffset? ExpiresAt, string SourceRevision,
    IReadOnlyList<ComposeServiceImpact> Services, IReadOnlyList<string> Issues);

internal sealed partial class DockerComposeSources
{
    internal async Task<ComposePreview> PreviewAsync(DockerReadGrant grant, ComposeSourceTarget target,
        string sourceRef, Func<DockerReadGrant, CancellationToken, Task<bool>> canManage,
        IComposePreviewRenderer renderer, CancellationToken ct)
    {
        await AuthorizeAsync();
        var (source, project, until) = await ResolveBoundAsync(grant, target, sourceRef, ct);
        var name = project.Name;
        if (!DockerStackValidation.IsValidProjectName(name) || DockerStackValidation.IsApplicationResourceName(name))
            return Blocked(["project_unverified"]);
        var admission = ComposeInputInspection.Inspect(source, ct, out var declared);
        if (!admission.CanRender) return Blocked(admission.Issues);

        await AuthorizeAsync();
        ComposeRenderResult render;
        try { render = await renderer.RenderAsync(name!, source.Inputs, source.Profiles, ct); }
        catch (DockerReadException e) when (e.ProblemCode == "docker.render_unverified")
        {
            await AuthorizeAsync();
            return Blocked(["render_unverified"]);
        }
        ct.ThrowIfCancellationRequested();
        await AuthorizeAsync();
        if (render.HasWarnings || string.IsNullOrWhiteSpace(render.Version) ||
            render.Json.Length is 0 or > 4194304) return Blocked(["render_unverified"]);

        ComposeServiceImpact[] impacts;
        string fingerprint;
        try
        {
            using var document = JsonDocument.Parse(render.Json, new JsonDocumentOptions
                { AllowDuplicateProperties = false, MaxDepth = 48 });
            var root = document.RootElement;
            DockerComposeSubsetValidation.RequireUnmanagedConfiguration(root);
            if (!root.TryGetProperty("name", out var resolved) || resolved.GetString() != name ||
                !root.TryGetProperty("services", out var services) || services.ValueKind != JsonValueKind.Object)
                return Blocked(["render_unverified"]);
            if (services.EnumerateObject().Any(s => !declared.Contains(s.Name)))
                return Blocked(["render_unverified"]);
            impacts = Impacts(services, project);
            fingerprint = Digest("deploy", target, source.Revision, render.Version, Canonical(root), impacts);
        }
        catch (Exception e) when (e is JsonException or DockerStackException or InvalidDataException or InvalidOperationException)
        {
            return Blocked(["render_unverified"]);
        }

        // Rendering may take time. Discard a result if its membership, source or authority changed.
        await ResolveBoundAsync(grant, target, sourceRef, ct);
        await AuthorizeAsync();
        var expires = clock.GetUtcNow().AddMinutes(2);
        if (expires > until) expires = until;
        if (expires <= clock.GetUtcNow()) throw Conflict();
        var review = For(grant, target).CreateProtector("review").Protect(JsonSerializer.Serialize(new
            { Fingerprint = fingerprint, Expires = expires, Source = Digest(sourceRef) }));
        return new(review, expires, source.Revision, impacts, []);

        ComposePreview Blocked(IReadOnlyList<string> issues) => new(null, null, source.Revision, [], issues);
        async Task AuthorizeAsync()
        {
            ct.ThrowIfCancellationRequested();
            if (!await canManage(grant, ct)) throw new UnauthorizedAccessException();
            ct.ThrowIfCancellationRequested();
        }
    }

    // Compose map enumeration is unordered. Arrays (including ordered overlays) retain their order.
    internal static byte[] Canonical(JsonElement root)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) Write(writer, root);
        return buffer.ToArray();

        static void Write(Utf8JsonWriter writer, JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var field in value.EnumerateObject().OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(field.Name);
                    Write(writer, field.Value);
                }
                writer.WriteEndObject();
            }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
            }
            else value.WriteTo(writer);
        }
    }

    // A config render cannot prove that a running container is unchanged. Report the upper bound.
    private static ComposeServiceImpact[] Impacts(JsonElement services, DockerProjectItem project)
    {
        var existing = project.Members.GroupBy(m => m.Service!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var result = new List<ComposeServiceImpact>();
        foreach (var service in services.EnumerateObject())
        {
            if (service.Name.Length is 0 or > 128 || !char.IsAsciiLetterOrDigit(service.Name[0]) ||
                service.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')) ||
                DockerStackValidation.IsApplicationResourceName(service.Name) ||
                !service.Value.TryGetProperty("image", out var image) || !DockerImageReference.IsValid(image.GetString()))
                throw new InvalidDataException();
            int mounts = 0, ports = 0;
            if (service.Value.TryGetProperty("volumes", out var volumes))
                foreach (var entry in volumes.EnumerateArray())
                {
                    if (!entry.TryGetProperty("source", out var src) || string.IsNullOrWhiteSpace(src.GetString()) ||
                        !entry.TryGetProperty("target", out var dst) || dst.GetString()?.StartsWith('/') != true)
                        throw new InvalidDataException();
                    mounts++;
                }
            if (service.Value.TryGetProperty("ports", out var bindings))
                foreach (var binding in bindings.EnumerateArray())
                {
                    if (!binding.TryGetProperty("target", out var port) || !port.TryGetInt32(out var number) || number is < 1 or > 65535)
                        throw new InvalidDataException();
                    ports++;
                }
            existing.Remove(service.Name, out var count);
            result.Add(new(service.Name, count == 0 ? "create" : "possible_replacement", count, mounts, ports));
        }
        if (result.Count == 0) throw new InvalidDataException();
        foreach (var (service, count) in existing)
            result.Add(new(service, "retain_orphan", count, 0, 0));
        return result.OrderBy(s => s.Service, StringComparer.Ordinal).ToArray();
    }
}
