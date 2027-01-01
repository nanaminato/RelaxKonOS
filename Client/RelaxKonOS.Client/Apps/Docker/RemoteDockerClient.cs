using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Client.Apps.Docker;

/// <summary>Typed JWT client for the server's local Docker facade.</summary>
public sealed class RemoteDockerClient(HttpClient http, IAuthSession session) : IRemoteDockerClient
{
    public Task<ComposeSourceReference> SelectComposeSourceAsync(SelectComposeSource request, CancellationToken cancellationToken = default) =>
        SendAsync<ComposeSourceReference>(HttpMethod.Post, DockerApiRoutes.ComposeSource, request, cancellationToken);

    public Task<ComposeReceipt> ApplyReviewedComposeAsync(ApplyReviewedCompose request, CancellationToken cancellationToken = default) =>
        ReceiptAsync(request.OperationId, request, cancellationToken);

    public Task<ComposeReceipt> GetReviewedComposeOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        ReceiptAsync(operationId, null, cancellationToken);

    private async Task<ComposeReceipt> ReceiptAsync(Guid id, ApplyReviewedCompose? request, CancellationToken ct)
    {
        if (id == Guid.Empty) throw new ArgumentException("Missing operation id.", nameof(id));
        var receipt = request == null
            ? await SendAsync<ComposeReceipt>(DockerApiRoutes.ComposeOperation.Replace("{operationId:guid}", id.ToString("D")), ct)
            : await SendAsync<ComposeReceipt>(HttpMethod.Post, DockerApiRoutes.ComposeApply, request, ct);
        return receipt.OperationId == id ? receipt : throw new JsonException("Unexpected Compose operation.");
    }

    public Task<ComposePreview> ReviewComposeSourceAsync(ReviewComposeSource request, CancellationToken cancellationToken = default) =>
        SendAsync<ComposePreview>(HttpMethod.Post, DockerApiRoutes.ComposeReview, request, cancellationToken);

    public Task<DockerInventorySnapshot> ObserveInventoryAsync(CancellationToken cancellationToken = default) =>
        SendAsync<DockerInventorySnapshot>(DockerApiRoutes.Inventory, cancellationToken);

    public Task<DockerStatusDto> GetStatusAsync(CancellationToken cancellationToken = default) => SendAsync<DockerStatusDto>(DockerApiRoutes.Status, cancellationToken);
    public Task<DockerResourceCatalog> GetCatalogAsync(CancellationToken cancellationToken = default) => SendAsync<DockerResourceCatalog>(DockerApiRoutes.Catalog, cancellationToken);
    public async Task<DockerContainerDetailsDto?> GetContainerAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await TrySendAsync<DockerContainerDetailsDto>(DockerApiRoutes.ContainerById.Replace("{id}", FullId(id)), cancellationToken);
        if (result != null && result.Id != id) throw new JsonException("Docker resource identity changed.");
        return result;
    }
    public Task<IReadOnlyList<DockerStackDto>> ListStacksAsync(CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<DockerStackDto>>(DockerApiRoutes.Stacks, cancellationToken);
    public Task<IReadOnlyList<DockerStackServiceDto>> ListStackServicesAsync(string name, CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<DockerStackServiceDto>>(DockerApiRoutes.StackServices.Replace("{name}", Uri.EscapeDataString(name)), cancellationToken);
    public async Task<IReadOnlyList<DockerResolutionTarget>> ListPendingResolutionsAsync(CancellationToken cancellationToken = default)
    {
        var targets = await SendAsync<DockerResolutionTarget[]>(DockerApiRoutes.PendingResolutions, cancellationToken);
        return targets.All(t => t is not null && t.OperationId != Guid.Empty && t.Resource is
            "container" or "container_creation" or "image" or "image_pull" or "image_import" or "image_build" or "network" or "network_creation" or "volume")
            && targets.Distinct().Count() == targets.Length ? targets : throw new JsonException("Invalid Docker pending list.");
    }

    public async Task<DockerChangeReview<DockerResolution>> ReviewResolutionAsync(DockerResolutionTarget target, CancellationToken cancellationToken = default)
    {
        var proof = await SendAsync<DockerChangeReview<DockerResolution>>(HttpMethod.Post, DockerApiRoutes.ResolutionReview, target, cancellationToken);
        return proof.OperationId == target.OperationId && proof.Change?.Target == target &&
            proof.Change.Effect is "expected" or "unchanged" or "diverged" &&
            proof.Change.BeforeRevision is { Length: 64 } && proof.Change.CurrentRevision is { Length: 64 } &&
            proof.Revision is { Length: 64 } && proof.ReviewId is { Length: 64 } &&
            proof.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds() &&
            !new[] { proof.Change.Identity, proof.Change.ObservedState, proof.Change.Action }.Any(string.IsNullOrWhiteSpace)
            ? proof : throw new JsonException("Unexpected Docker resolution review.");
    }

    public async Task<DockerChangeReceipt> ApplyResolutionAsync(DockerChangeCommit<DockerResolution> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.ResolutionApply, request, cancellationToken));

    public async Task<DockerChangeReview<DockerContainerChange>> ReviewContainerChangeAsync(DockerContainerChange request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerChangeReview<DockerContainerChange>>(HttpMethod.Post, DockerApiRoutes.ContainerReview, request, cancellationToken);
        return review.Change == request && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker container review.");
    }

    public async Task<DockerChangeReceipt> ApplyContainerChangeAsync(DockerChangeCommit<DockerContainerChange> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.ContainerApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetContainerOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.ContainerOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));

    private static DockerChangeReceipt CheckReceipt(Guid operationId, DockerChangeReceipt receipt) =>
        operationId != Guid.Empty && receipt.OperationId == operationId && receipt.Phase is "verified" or "refused" or "reconcile" or "dispatching" or "resolved"
        && (receipt.Phase == "resolved") == (receipt.ProblemCode == "docker.current_state_accepted")
        && receipt.Success == (receipt.Phase == "verified") ? receipt : throw new JsonException("Unexpected Docker change receipt.");
    /// <summary>Parses a definition without applying it. The answer is what the operator approves.</summary>
    public Task<DockerStackPreviewDto> PreviewStackAsync(DockerStackDefinitionDto definition, CancellationToken cancellationToken = default) =>
        SendAsync<DockerStackPreviewDto>(HttpMethod.Post, DockerApiRoutes.StackPreview, definition, cancellationToken);
    public Task<DockerStackOperationDto> DeployStackAsync(DockerStackDeployRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DockerStackOperationDto>(HttpMethod.Post, DockerApiRoutes.StackDeploy, request, idempotencyKey, cancellationToken);
    public Task<DockerSourceUninstallReview> ReviewSourceUninstallAsync(string name, CancellationToken cancellationToken = default) =>
        PostUninstallAsync<DockerSourceUninstallReview>(DockerApiRoutes.SourceUninstallReview.Replace("{name}", Uri.EscapeDataString(name)), null, cancellationToken);

    public Task<DockerSourceUninstallAuthorization> AuthorizeSourceUninstallAsync(string name, DockerSourceUninstallRequest request, CancellationToken cancellationToken = default) =>
        PostUninstallAsync<DockerSourceUninstallAuthorization>(DockerApiRoutes.SourceUninstallAuthorize.Replace("{name}", Uri.EscapeDataString(name)), request, cancellationToken);

    public async Task RevokeSourceUninstallAsync(string authorizationId, CancellationToken cancellationToken = default)
    {
        if (!DockerApiRoutes.IsSourceAuthorization(authorizationId)) throw new InvalidDataException();
        using var response = await PostProtectedAsync(DockerApiRoutes.SourceUninstallRevoke,
            new DockerSourceUninstallRevoke(authorizationId), System.Net.HttpStatusCode.NoContent, cancellationToken);
    }

    private async Task<T> PostUninstallAsync<T>(string route, object? body, CancellationToken ct)
    {
        using var response = await PostProtectedAsync(route, body, System.Net.HttpStatusCode.OK, ct);
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct) ?? throw new InvalidDataException();
    }

    private async Task<HttpResponseMessage> PostProtectedAsync(string route, object? body, System.Net.HttpStatusCode status, CancellationToken ct)
    {
        if (session.State != AuthSessionState.Authenticated || session.EffectiveBaseUrl is not { } server || session.Tokens is not { } tokens)
            throw new UnauthorizedAccessException();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(server), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        if (body != null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        var response = await http.SendAsync(request, ct);
        if (response.StatusCode == status && response.Headers.CacheControl?.NoStore == true &&
            response.Headers.TryGetValues("Referrer-Policy", out var policy) && policy.SequenceEqual(["no-referrer"]))
            return response;
        response.Dispose();
        throw new InvalidDataException();
    }

    public Task<DockerStackActionReview> ReviewStackActionAsync(string name, DockerStackOperationKind action, CancellationToken cancellationToken = default) =>
        SendAsync<DockerStackActionReview>(HttpMethod.Post,
            DockerApiRoutes.StackActionReview.Replace("{name}", Uri.EscapeDataString(name)).Replace("{action}", DockerStackActionRoutes.Segment(action)),
            new { }, cancellationToken);
    public Task<DockerStackOperationDto> ApplyStackActionAsync(string name, DockerStackOperationKind action, DockerStackActionRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DockerStackOperationDto>(HttpMethod.Post,
            DockerApiRoutes.StackAction.Replace("{name}", Uri.EscapeDataString(name)).Replace("{action}", DockerStackActionRoutes.Segment(action)),
            request, idempotencyKey, cancellationToken);
    public async Task<DockerStackOperationDto?> GetStackOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        await TrySendAsync<DockerStackOperationDto>(DockerApiRoutes.StackOperation(operationId), cancellationToken);
    public Task<IReadOnlyList<DockerStackOperationDto>> ListStackOperationsAsync(string name, int limit = 20, CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<DockerStackOperationDto>>(DockerApiRoutes.StackOperations.Replace("{name}", Uri.EscapeDataString(name)) + $"?limit={limit}", cancellationToken);
    public async Task<DockerStackOperationDiagnosticsDto?> GetStackOperationDiagnosticsAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        await TrySendAsync<DockerStackOperationDiagnosticsDto>(DockerApiRoutes.StackOperationDiagnosticsRoute(operationId), cancellationToken);
    public Task<DockerStackOperationDto> CancelStackOperationAsync(Guid operationId, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DockerStackOperationDto>(HttpMethod.Post, DockerApiRoutes.StackOperationCancelRoute(operationId), null, idempotencyKey, cancellationToken);
    public async Task<DockerImageImport> ExportImageAsync(string imageId, CancellationToken cancellationToken = default)
    {
        if (!DockerImageRemoval.FullId(imageId)) throw new ArgumentException(nameof(imageId));
        var result = await SendAsync<DockerImageImport>(DockerApiRoutes.ImageExport.Replace("{imageId}", imageId), cancellationToken);
        return result.ImageId == imageId && result.ContentBase64 is { Length: > 0 and <= DockerImportArchive.MaxEncodedBytes }
            ? result : throw new JsonException("Unexpected Docker export.");
    }

    public async Task<DockerImageBuildReview> ReviewImageBuildAsync(DockerImageBuild request, CancellationToken cancellationToken = default)
    {
        var proof = await SendAsync<DockerImageBuildReview>(HttpMethod.Post, DockerApiRoutes.ImageBuildReview, request, cancellationToken);
        return proof.ContextDigest == request.ContextDigest && proof.Reference == request.Reference &&
            proof.StageBases is { Count: > 0 and <= DockerBuildContext.MaxStages } &&
            proof.StageBases.All(b => b == "scratch" || DockerImageRemoval.FullId(b)) && proof.FileCount is > 0 and <= 1024 &&
            proof.OperationId != Guid.Empty && proof.Revision is { Length: 64 } && proof.ReviewId is { Length: 64 } &&
            proof.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? proof : throw new JsonException("Unexpected Docker build review.");
    }

    public async Task<DockerChangeReceipt> ApplyImageBuildAsync(DockerChangeCommit<DockerImageBuild> request,
        CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.ImageBuildApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetImageBuildOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.ImageBuildOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));

    public async Task<DockerImageImportReview> ReviewImageImportAsync(DockerImageImport request, CancellationToken cancellationToken = default)
    {
        var proof = await SendAsync<DockerImageImportReview>(HttpMethod.Post, DockerApiRoutes.ImageImportReview, request, cancellationToken);
        return proof.ImageId == request.ImageId && DockerImageRemoval.FullId(proof.ImageId) &&
            DockerImageRemoval.FullId(proof.ArchiveDigest) && proof.LayerCount is > 0 and <= 128 &&
            proof.OperationId != Guid.Empty && proof.Revision is { Length: 64 } && proof.ReviewId is { Length: 64 } &&
            proof.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? proof : throw new JsonException("Unexpected Docker import review.");
    }

    public async Task<DockerChangeReceipt> ApplyImageImportAsync(DockerChangeCommit<DockerImageImport> request,
        CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.ImageImportApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetImageImportOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.ImageImportOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));

    public async Task<DockerChangeReview<DockerImageOperationRequest>> ReviewImagePullAsync(DockerImageOperationRequest request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerChangeReview<DockerImageOperationRequest>>(HttpMethod.Post, DockerApiRoutes.ImagePullReview, request, cancellationToken);
        return review.Change == request && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker pull review.");
    }

    public async Task<DockerChangeReceipt> ApplyImagePullAsync(DockerChangeCommit<DockerImageOperationRequest> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.ImagePullApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetImagePullOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.ImagePullOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));

    public async Task<DockerChangeReview<DockerImageRemoval>> ReviewImageRemovalAsync(DockerImageRemoval request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerChangeReview<DockerImageRemoval>>(HttpMethod.Post, DockerApiRoutes.ImageReview, request, cancellationToken);
        return review.Change == request && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker image review.");
    }

    public async Task<DockerChangeReceipt> ApplyImageRemovalAsync(DockerChangeCommit<DockerImageRemoval> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.ImageApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetImageOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.ImageOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));

    public async Task<DockerContainerCreationReview> ReviewContainerCreationAsync(DockerContainerCreateRequest request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerContainerCreationReview>(HttpMethod.Post, DockerApiRoutes.ContainerCreationReview, request, cancellationToken);
        return DockerImageRemoval.FullId(review.ImageId) && review.NetworkId is { Length: 64 } &&
            review.NetworkId.All(char.IsAsciiHexDigitLower) && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker container creation review.");
    }

    public async Task<DockerChangeReceipt> ApplyContainerCreationAsync(DockerChangeCommit<DockerContainerCreateRequest> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.ContainerCreationApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetContainerCreationOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.ContainerCreationOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));
    public async Task<DockerStackDefinitionDto?> GetStackDefinitionAsync(string name, CancellationToken cancellationToken = default) => await TrySendAsync<DockerStackDefinitionDto>(DockerApiRoutes.StackDefinition.Replace("{name}", Uri.EscapeDataString(name)), cancellationToken);
    public async Task<DockerChangeReview<DockerNetworkCreateRequest>> ReviewNetworkCreationAsync(DockerNetworkCreateRequest request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerChangeReview<DockerNetworkCreateRequest>>(HttpMethod.Post, DockerApiRoutes.NetworkCreationReview, request, cancellationToken);
        return review.Change == request && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker network review.");
    }

    public async Task<DockerChangeReceipt> ApplyNetworkCreationAsync(DockerChangeCommit<DockerNetworkCreateRequest> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.NetworkCreationApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetNetworkCreationOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.NetworkCreationOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));
    public async Task<DockerChangeReview<DockerVolumeChange>> ReviewVolumeAsync(DockerVolumeChange request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerChangeReview<DockerVolumeChange>>(HttpMethod.Post, DockerApiRoutes.VolumeReview, request, cancellationToken);
        return request.Matches(review.Change) && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker volume review.");
    }

    public async Task<DockerChangeReceipt> ApplyVolumeAsync(DockerChangeCommit<DockerVolumeChange> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.VolumeApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetVolumeOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.VolumeOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));
    public async Task<DockerNetworkDetailsDto?> GetNetworkAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await TrySendAsync<DockerNetworkDetailsDto>(DockerApiRoutes.NetworkById.Replace("{id}", FullId(id)), cancellationToken);
        if (result != null && result.Id != id) throw new JsonException("Docker resource identity changed.");
        return result;
    }
    public async Task<DockerVolumeDetailsDto?> GetVolumeAsync(string name, CancellationToken cancellationToken = default)
    {
        var result = await TrySendAsync<DockerVolumeDetailsDto>(DockerApiRoutes.VolumeByName.Replace("{name}", Uri.EscapeDataString(name)), cancellationToken);
        if (result != null && result.Name != name) throw new JsonException("Docker resource identity changed.");
        return result;
    }
    public async Task<DockerChangeReview<DockerNetworkRemoval>> ReviewNetworkRemovalAsync(DockerNetworkRemoval request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerChangeReview<DockerNetworkRemoval>>(HttpMethod.Post, DockerApiRoutes.NetworkReview, request, cancellationToken);
        return review.Change == request && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker network review.");
    }

    public async Task<DockerChangeReceipt> ApplyNetworkRemovalAsync(DockerChangeCommit<DockerNetworkRemoval> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.NetworkApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetNetworkOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.NetworkOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));

    public async Task<DockerContainerLogsDto?> GetContainerLogsAsync(string id, int tail = 200, CancellationToken cancellationToken = default) => await TrySendAsync<DockerContainerLogsDto>($"{DockerApiRoutes.ContainerLogs.Replace("{id}", FullId(id))}?tail={tail}", cancellationToken);
    public async Task<DockerContainerStatsDto?> GetContainerStatsAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await TrySendAsync<DockerContainerStatsDto>(DockerApiRoutes.ContainerStats.Replace("{id}", FullId(id)), cancellationToken);
        if (result != null && result.ContainerId != id) throw new JsonException("Docker resource identity changed.");
        return result;
    }
    public async Task<DockerChangeReview<DockerEngineChange>> ReviewEngineChangeAsync(DockerEngineChange request, CancellationToken cancellationToken = default)
    {
        var review = await SendAsync<DockerChangeReview<DockerEngineChange>>(HttpMethod.Post, DockerApiRoutes.EngineReview, request, cancellationToken);
        return review.Change == request && review.OperationId != Guid.Empty && review.Revision is { Length: 64 } &&
            review.ReviewId is { Length: 64 } && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new JsonException("Unexpected Docker engine review.");
    }

    public async Task<DockerChangeReceipt> ApplyEngineChangeAsync(DockerChangeCommit<DockerEngineChange> request, CancellationToken cancellationToken = default) =>
        CheckReceipt(request.Review.OperationId, await SendAsync<DockerChangeReceipt>(HttpMethod.Post, DockerApiRoutes.EngineApply, request, cancellationToken));

    public async Task<DockerChangeReceipt> GetEngineOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendAsync<DockerChangeReceipt>(DockerApiRoutes.EngineOperation.Replace("{operationId:guid}", operationId.ToString("D")), cancellationToken));

    public Task<DockerProxyStatusDto> GetProxyStatusAsync(CancellationToken cancellationToken = default) => SendAsync<DockerProxyStatusDto>(DockerProxyApiRoutes.Proxy, cancellationToken);
    public string ProxySession => session.State == AuthSessionState.Authenticated && session.Tokens != null && session.EffectiveBaseUrl != null
        ? ProxyScope(session.EffectiveBaseUrl.ToString(), session.Tokens.AccessToken) : "";

    private static string ProxyScope(string url, string token) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url + "\n" + token)));

    public async Task<DockerProxyReview> ReviewProxyAsync(DockerProxyChange change, string owner, CancellationToken cancellationToken = default)
    {
        var review = await SendProxyAsync<DockerProxyReview>(owner, DockerProxyApiRoutes.Review, change, cancellationToken);
        return review.OperationId != Guid.Empty && review.Revision is { Length: 64 } && review.ReviewId is { Length: 64 }
            && review.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? review : throw new DockerProxyRequestException("docker.proxy.problem.request_failed");
    }

    public async Task<DockerChangeReceipt> ApplyProxyAsync(DockerChangeCommit<DockerProxyChange> commit, string owner, CancellationToken cancellationToken = default) =>
        CheckReceipt(commit.Review.OperationId, await SendProxyAsync<DockerChangeReceipt>(owner, DockerProxyApiRoutes.Apply, commit, cancellationToken));

    public async Task<DockerChangeReceipt> GetProxyOperationAsync(Guid operationId, string owner, CancellationToken cancellationToken = default) =>
        CheckReceipt(operationId, await SendProxyAsync<DockerChangeReceipt>(owner,
            DockerProxyApiRoutes.Operation.Replace("{operationId:guid}", operationId.ToString("D")), null, cancellationToken));

    private async Task<T> SendProxyAsync<T>(string owner, string route, object? body, CancellationToken cancellationToken)
    {
        var url = session.EffectiveBaseUrl;
        var token = session.Tokens?.AccessToken;
        if (url == null || token == null || owner != ProxyScope(url.ToString(), token) || owner != ProxySession)
            throw new DockerProxyRequestException("docker.error.not_signed_in");
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(new Uri(url), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        using var response = await http.SendAsync(request, cancellationToken);
        if (owner != ProxySession) throw new InvalidOperationException(LocalizedText.Get("docker.error.not_signed_in"));
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict)
                throw new DockerProxyRequestException(await ReadProblemCodeAsync(response, "docker.proxy.problem.request_failed", cancellationToken));
            response.EnsureSuccessStatusCode();
        }
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken)
            ?? throw new InvalidOperationException(LocalizedText.Get("docker.error.empty_response"));
    }

    private static async Task<string> ReadProblemCodeAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            // The server sends the code both as the problem title and as an extension member, so
            // either is accepted; a body that is not a problem document carries no code at all.
            if (root.TryGetProperty("problemCode", out var code) && code.GetString() is { Length: > 0 } extension)
                return extension;
            if (root.TryGetProperty("title", out var title) && title.GetString() is { Length: > 0 } fromTitle && fromTitle.StartsWith("docker.", StringComparison.Ordinal))
                return fromTitle;
        }
        catch (JsonException) { /* A non-JSON body cannot carry a problem code. */ }
        return fallback;
    }

    private Task<T> SendAsync<T>(string route, CancellationToken cancellationToken) => SendAsync<T>(HttpMethod.Get, route, null, cancellationToken);
    public Task<DockerStackOperationDto?> GetStackOperationByRequestAsync(string requestKey, CancellationToken cancellationToken = default) =>
        TrySendAsync<DockerStackOperationDto>(DockerApiRoutes.StackOperationByRequest, cancellationToken, requestKey);

    private static void RequireReadAccess(HttpResponseMessage response)
    {
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException(LocalizedText.Get(response.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "docker.error.read_permission" : "docker.error.not_signed_in"));
    }

    private static string FullId(string id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitLower)
        ? id : throw new ArgumentException("A full Docker resource ID is required.", nameof(id));

    private async Task<T?> TrySendAsync<T>(string route, CancellationToken cancellationToken, string? requestKey = null) where T : class
    {
        if (session.State != AuthSessionState.Authenticated || session.Tokens is null || session.EffectiveBaseUrl is null)
            throw new InvalidOperationException(LocalizedText.Get("docker.error.not_signed_in"));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(session.EffectiveBaseUrl), route.TrimStart('/')));
        if (requestKey is not null) request.Headers.Add("Idempotency-Key", requestKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Tokens.AccessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        RequireReadAccess(response);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken);
    }
    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken cancellationToken) =>
        await SendAsync<T>(method, route, body, null, cancellationToken);

    /// <summary>
    /// A mutating stack call carries an idempotency key, so a retry after an unanswered request returns
    /// the operation that was already created instead of starting a second deployment of the same stack.
    /// </summary>
    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        if (session.State != AuthSessionState.Authenticated || session.Tokens is null || session.EffectiveBaseUrl is null)
            throw new InvalidOperationException(LocalizedText.Get("docker.error.not_signed_in"));
        using var request = new HttpRequestMessage(method, new Uri(new Uri(session.EffectiveBaseUrl), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Tokens.AccessToken);
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        using var response = await http.SendAsync(request, cancellationToken);
        if (method == HttpMethod.Get) RequireReadAccess(response);
        if (!response.IsSuccessStatusCode)
            throw new DockerStackRequestException(await ReadProblemCodeAsync(response, "docker.operation_failed", cancellationToken));
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken)
            ?? throw new InvalidOperationException(LocalizedText.Get("docker.error.empty_response"));
    }
}
