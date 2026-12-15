using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.Protocol.Docker;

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

internal sealed record ComposeDeployIntent(ComposeSourceTarget Target, string SourceRef, string ReviewId);

// Never serialize this server-side candidate. Only the pinned bytes may be passed to the execution boundary.
internal sealed class VerifiedComposeCandidate(string project, ComposeSourceSnapshot source,
    string fingerprint, DateTimeOffset expiresAt, IReadOnlyList<ComposeServiceImpact> impacts)
{
    internal string Project { get; } = project;
    internal ComposeSourceSnapshot Source { get; } = source;
    internal string Fingerprint { get; } = fingerprint;
    internal DateTimeOffset ExpiresAt { get; } = expiresAt;
    internal IReadOnlyList<ComposeServiceImpact> Impacts { get; } = impacts;
}

internal sealed partial class DockerComposeSources
{
    internal async Task<ComposePreview> PreviewAsync(DockerReadGrant grant, ComposeSourceTarget target,
        string sourceRef, Func<DockerReadGrant, CancellationToken, Task<bool>> canManage,
        IComposePreviewRenderer renderer, CancellationToken ct) =>
        (await EvaluateAsync(grant, target, sourceRef, canManage, renderer, null, ct)).Preview;

    private sealed record Review(string Fingerprint, DateTimeOffset Expires, string Source);
    private sealed record Evaluation(ComposePreview Preview, VerifiedComposeCandidate? Candidate);

    internal async Task<VerifiedComposeCandidate> RevalidateAsync(DockerReadGrant grant, ComposeDeployIntent intent,
        Func<DockerReadGrant, CancellationToken, Task<bool>> canExecute, IComposePreviewRenderer renderer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await canExecute(grant, ct)) throw new UnauthorizedAccessException();
        if (intent.ReviewId is not { Length: > 0 and <= 4096 } || intent.SourceRef is not { Length: > 0 and <= 131072 })
            throw Conflict();
        Review review;
        try
        {
            var protector = For(grant, intent.Target).CreateProtector("review");
            review = JsonSerializer.Deserialize<Review>(protector.Unprotect(intent.ReviewId)) ?? throw Conflict();
        }
        catch (CryptographicException) { throw Conflict(); }
        if (review.Expires <= clock.GetUtcNow() || review.Source != Digest(intent.SourceRef)) throw Conflict();
        var result = await EvaluateAsync(grant, intent.Target, intent.SourceRef, canExecute, renderer, review, ct);
        return result.Candidate ?? throw Conflict();
    }

    private async Task<Evaluation> EvaluateAsync(DockerReadGrant grant, ComposeSourceTarget target,
        string sourceRef, Func<DockerReadGrant, CancellationToken, Task<bool>> canManage,
        IComposePreviewRenderer renderer, Review? expected, CancellationToken ct)
    {
        await AuthorizeAsync();
        var (source, project, until, inventory) = await ResolveBoundAsync(grant, target, sourceRef, ct);
        if (inventory == null) return Blocked(["inventory_incomplete"]);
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
            fingerprint = Digest("deploy", target, source.Revision, inventory, render.Version, Canonical(root), impacts);
        }
        catch (Exception e) when (e is JsonException or DockerStackException or InvalidDataException or InvalidOperationException)
        {
            return Blocked(["render_unverified"]);
        }

        // Rendering may take time. Discard a result if its membership, source or authority changed.
        var latest = await ResolveBoundAsync(grant, target, sourceRef, ct);
        if (latest.Inventory != inventory) throw Conflict();
        await AuthorizeAsync();
        if (expected != null)
        {
            if (expected.Fingerprint != fingerprint || expected.Expires <= clock.GetUtcNow() || expected.Expires > until)
                throw Conflict();
            return new(new(null, null, source.Revision, impacts, []),
                new(name!, latest.Snapshot, fingerprint, expected.Expires, impacts));
        }
        var expires = clock.GetUtcNow().AddMinutes(2);
        if (expires > until) expires = until;
        if (expires <= clock.GetUtcNow()) throw Conflict();
        var review = For(grant, target).CreateProtector("review").Protect(JsonSerializer.Serialize(
            new Review(fingerprint, expires, Digest(sourceRef))));
        return new(new(review, expires, source.Revision, impacts, []), null);

        Evaluation Blocked(IReadOnlyList<string> issues) => new(new(null, null, source.Revision, [], issues), null);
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
