using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>Raised when a saved proxy preference is unusable; the message is a localization key.</summary>
public sealed class DockerProxyValidationException(string problemCode) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
}

public interface IDockerProxyService
{
    /// <summary>Saved preference, per-layer outcome, and the proxy the daemon actually reports.</summary>
    Task<DockerProxyStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Owns the shared outbound-proxy preference and installs its Docker layers. The build layer needs
/// no host change because the Server already controls its own docker child processes; the daemon
/// layer is delegated to <see cref="IDockerEngineProxyConfigurator"/>.
/// </summary>
public sealed class DockerProxyService(
    IDockerProxySettingsRepository settings,
    IDockerProxyResolver resolver,
    IDockerEngineProxyConfigurator configurator,
    IDockerEngineService engine,
    IDockerDesktopProxyReader desktopProxy,
    ILogger<DockerProxyService> logger) : IDockerProxyService
{
    private readonly SemaphoreSlim _mutations = new(1, 1);

    internal DockerComposeExecution Execution { private get; set; } = DockerComposeExecution.Shared;

    public async Task<DockerProxyStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        // An explicit host status read must observe a stopped listener or changed Mihomo port,
        // even while download/build consumers still hold the short resolution cache.
        resolver.Invalidate();
        var resolution = await resolver.ResolveAsync(cancellationToken);
        var saved = await ReadSavedAsync(cancellationToken);
        var engineState = await SafeReadEngineProxyAsync(cancellationToken);
        var desktop = ReadDesktopProxy();
        LogReportedProxy(engineState);
        return Describe(resolution, saved, engineState, desktop,
            [BuildLayer(resolution), EngineLayer(resolution, saved, engineState, desktop)]);
    }

    private static string Preference(DockerProxySetting? saved) =>
        DockerChangeProof<DockerProxyChange>.Hash(new { saved });

    internal async Task<DockerProxySnapshot> InspectAsync(CancellationToken ct)
    {
        DockerProxySetting? saved;
        try { saved = await settings.GetAsync(ct); }
        catch (DockerProxySecretUnreadableException)
        {
            throw new DockerProxyValidationException(DockerProxyProblem.StoredValueUnreadable);
        }
        var native = configurator.IsSupported ? await configurator.ObserveAsync(ct) : null;
        var status = await GetStatusAsync(ct);
        if (status.Revision != Preference(saved)) throw new DockerReadException("docker.resources.facts_changed");
        return new(status.Revision, saved != null, saved?.EngineApplied == true, native,
            status.ManagedProxyAvailable, DockerProxySnapshot.ManagedHash(status.ManagedProxyEndpoint),
            status.Layers.Single(layer => layer.Target == DockerProxyTarget.Engine).State == DockerProxyLayerState.Applied,
            DockerChangeProof<DockerProxyChange>.Hash(new { status.EffectiveHttpProxy, status.EffectiveHttpsProxy,
                status.EffectiveNoProxy, status.DesktopProxy }));
    }

    // Resolve and validate the proposed configuration without publishing it to any of
    // the shared download consumers. The applied record changes only after host acceptance.
    internal async Task<DockerProxyStatusDto> PublishAsync(DockerProxyChange change, DockerProxySnapshot reviewed,
        Guid actor, CancellationToken ct)
    {
        await _mutations.WaitAsync(ct);
        try
        {
            if (reviewed != await InspectAsync(ct) || !reviewed.Matches(change))
                throw new DockerProxyValidationException("docker.resources.facts_changed");
            var next = change.Settings is { } draft ? Normalize(draft, actor) : null;
            if (resolver is not DockerProxyResolver shared) throw new InvalidDataException();
            if (next is { ApplyToEngine: true } && configurator.Platform == "linux-systemd" &&
                (next.HttpProxy.Contains('@') || next.HttpsProxy.Contains('@')))
                throw new DockerProxyValidationException(DockerProxyProblem.ConfigurationInvalid);
            var resolution = await shared.ResolveDraftAsync(next, ct);
            if (resolution.ProblemCode.Length != 0) throw new DockerProxyValidationException(resolution.ProblemCode);
            if (next is { Enabled: true, Source: DockerProxySource.ManagedProxy } &&
                DockerProxySnapshot.ManagedHash(resolution.ManagedProxyEndpoint) != reviewed.Managed)
                throw new DockerProxyValidationException("docker.resources.facts_changed");

            using var lease = Execution.Acquire<IDockerProxyProjection>(DockerComposeExecution.ProxyProjectionEntryType);
            var changeKind = lease.Executor.DecideEngineChange(resolution, configurator.IsSupported, true);
            var install = next?.ApplyToEngine == true;
            if (changeKind != (install ? DockerProxyEngineChange.Install : DockerProxyEngineChange.Retire))
                throw new DockerProxyValidationException(DockerProxyProblem.EngineApplyFailed);
            if (install || reviewed.Applied)
            {
                if (reviewed.Native == null) throw new DockerProxyValidationException(DockerProxyProblem.EngineApplyFailed);
                var result = await configurator.ApplyAsync(install, resolution, reviewed.Native.Revision, ct);
                if (!result.Success) throw new DockerReadException(result.ProblemCode);
            }
            if (next == null) await settings.DeleteAsync(ct);
            else
            {
                next.EngineApplied = install;
                await settings.SaveAsync(next, ct);
            }
            resolver.Invalidate();
            var status = await GetStatusAsync(ct);
            if (status.Revision != Preference(next)) throw new InvalidDataException();
            return status;
        }
        finally { _mutations.Release(); }
    }

    private DockerProxyLayerDto BuildLayer(DockerProxyResolution resolution)
    {
        using var lease = Execution.Acquire<IDockerProxyProjection>(DockerComposeExecution.ProxyProjectionEntryType);
        return lease.Executor.BuildLayer(resolution);
    }

    private DockerProxyLayerDto EngineLayer(DockerProxyResolution resolution, DockerProxySetting? saved,
        DockerEngineProxyState? engineState, DockerDesktopProxyDto? desktop)
    {
        using var lease = Execution.Acquire<IDockerProxyProjection>(DockerComposeExecution.ProxyProjectionEntryType);
        return lease.Executor.EngineLayer(resolution, saved?.EngineApplied == true, saved?.EngineProblemCode ?? string.Empty,
            configurator.IsSupported, engineState, desktop);
    }

    private DockerProxyStatusDto Describe(DockerProxyResolution resolution, DockerProxySetting? saved, DockerEngineProxyState? engineState, DockerDesktopProxyDto? desktop, IReadOnlyList<DockerProxyLayerDto> layers) =>
        new(ToDto(saved), layers,
            engineState?.HttpProxy ?? string.Empty, engineState?.HttpsProxy ?? string.Empty, engineState?.NoProxy ?? string.Empty,
            resolution.ManagedProxyEndpoint, resolution.ManagedProxyAvailable, configurator.Platform, Preference(saved), desktop);

    /// <summary>
    /// Validates and normalizes the request. The managed source derives its URLs from the proxy
    /// runtime, so a caller cannot point Docker at an arbitrary endpoint through this source.
    /// </summary>
    internal static DockerProxySetting Normalize(DockerProxySettingsDto request, Guid actorUserId)
    {
        if (!Enum.IsDefined(request.Source) || request.HttpProxy == null || request.HttpsProxy == null || request.NoProxy == null ||
            !DockerProxyValidation.TryNormalize(request.HttpProxy, out var httpProxy) ||
            !DockerProxyValidation.TryNormalize(request.HttpsProxy, out var httpsProxy) ||
            request.Source == DockerProxySource.ManagedProxy && (httpProxy.Length != 0 || httpsProxy.Length != 0))
            throw new DockerProxyValidationException(DockerProxyProblem.ConfigurationInvalid);
        if (!DockerProxyValidation.TryNormalizeBypassList(request.NoProxy, out var noProxy)
            || !DockerProxyValidation.IsValidBypassList(noProxy))
            throw new DockerProxyValidationException(DockerProxyProblem.ConfigurationInvalid);
        if (request.Enabled && request.Source == DockerProxySource.Custom)
        {
            if (!DockerProxyValidation.IsValidProxyUrl(httpProxy)) throw new DockerProxyValidationException(DockerProxyProblem.ConfigurationInvalid);
            if (httpsProxy.Length > 0 && !DockerProxyValidation.IsValidProxyUrl(httpsProxy)) throw new DockerProxyValidationException(DockerProxyProblem.ConfigurationInvalid);
        }

        var managed = request.Source == DockerProxySource.ManagedProxy;
        return new DockerProxySetting
        {
            Enabled = request.Enabled,
            Source = request.Source,
            // A managed-proxy source stores no URLs of its own: keeping stale custom values would
            // silently resurrect them if the source were switched back.
            HttpProxy = managed ? string.Empty : httpProxy,
            HttpsProxy = managed ? string.Empty : httpsProxy,
            NoProxy = noProxy,
            ApplyToEngine = request.Enabled && request.ApplyToEngine,
            ApplyToBuild = request.Enabled && request.ApplyToBuild,
            ApplyToImageTags = request.Enabled && request.ApplyToImageTags,
            ApplyToRuntimeDownloads = request.Enabled && request.ApplyToRuntimeDownloads,
            // A new preference has not been installed on the host yet, so the previous outcome is
            // discarded: the values it described no longer apply.
            EngineApplied = false,
            EngineProblemCode = string.Empty,
            UpdatedAt = DateTimeOffset.UtcNow,
            UpdatedBy = actorUserId.ToString("D"),
        };
    }

    private static DockerProxySettingsDto ToDto(DockerProxySetting? saved) => saved is null
        ? new DockerProxySettingsDto(false, DockerProxySource.Custom, string.Empty, string.Empty, string.Empty, false, false, false, false)
        : new DockerProxySettingsDto(saved.Enabled, saved.Source, saved.HttpProxy, saved.HttpsProxy, saved.NoProxy,
            saved.ApplyToEngine, saved.ApplyToBuild, saved.ApplyToImageTags, saved.ApplyToRuntimeDownloads);

    private async Task<DockerProxySetting?> ReadSavedAsync(CancellationToken cancellationToken)
    {
        try { return await settings.GetAsync(cancellationToken); }
        catch (DockerProxySecretUnreadableException)
        {
            logger.LogWarning("The stored Docker proxy value cannot be decrypted.");
            return null;
        }
    }

    private async Task<DockerEngineProxyState?> SafeReadEngineProxyAsync(CancellationToken cancellationToken)
    {
        try { return await engine.GetProxyStateAsync(cancellationToken); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Docker Desktop's own stored proxy, when this host has one. The read is a diagnostic side
    /// channel, so a missing or unreadable file never turns a status read into a failure.
    /// </summary>
    private DockerDesktopProxyDto? ReadDesktopProxy()
    {
        try { return desktopProxy.Read(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The Docker Desktop settings file could not be read.");
            return null;
        }
    }

    /// <summary>
    /// The daemon's reported proxy is shown to the operator verbatim, but a log line has a wider
    /// audience than the operator, so anything embedding a credential is masked before it is written.
    /// </summary>
    private void LogReportedProxy(DockerEngineProxyState? state)
    {
        if (state is null || state.HttpProxy.Length == 0 && state.HttpsProxy.Length == 0) return;
        logger.LogDebug("Docker daemon reports a proxy. HttpProxy={HttpProxy} HttpsProxy={HttpsProxy} NoProxy={NoProxy}",
            DockerProxyValidation.MaskProxy(state.HttpProxy),
            DockerProxyValidation.MaskProxy(state.HttpsProxy),
            DockerProxyValidation.MaskProxy(state.NoProxy));
    }
}
