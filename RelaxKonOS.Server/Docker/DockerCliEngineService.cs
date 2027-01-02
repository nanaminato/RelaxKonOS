using System.Diagnostics;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule;
using System.ComponentModel;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>
/// Local-only Docker provider. Docker itself selects the platform-specific named pipe or Unix
/// socket, keeping all transport details out of endpoints and clients. It deliberately uses
/// fixed argument lists (never user-provided shell strings).
/// </summary>
public sealed partial class DockerCliEngineService(DockerCliEngineOptions options, IDockerProxyResolver proxyResolver, ILogger<DockerCliEngineService> logger) : IDockerEngineService
{
    private string? PinnedEndpoint { get; init; }

    internal bool PermitsPinnedWrite(IReadOnlyList<string> arguments) =>
        Lifecycle?.Permits(arguments) == true || Reinstall?.Permits(arguments) == true;

    internal DockerCliEngineService PinRead(string endpoint)
    {
        if (!LocalDockerInventoryReader.Supports(endpoint)) throw new DockerReadException("docker.endpoint_unsupported");
        return new(options, proxyResolver, logger) { PinnedEndpoint = endpoint };
    }

    internal async Task<string?> SelectedLocalEndpointAsync(CancellationToken ct)
    {
        if (PinnedEndpoint != null) return PinnedEndpoint;
        // Resolve the same context the host CLI would use. Never redirect a remote context to a local daemon.
        var selected = Environment.GetEnvironmentVariable("DOCKER_HOST");
        if (string.IsNullOrEmpty(selected) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_CONTEXT")))
        {
            var context = await RunAsync(writing: false, ["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"], ct, CommandTimeout.Status);
            ct.ThrowIfCancellationRequested();
            if (!context.Success) throw new DockerReadException(ToProblemCode(context));
            selected = context.Output.Trim();
        }
        return LocalDockerInventoryReader.Supports(selected) ? selected : null;
    }

    public async Task<bool> UsesLocalComposeEndpointAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            != System.Runtime.InteropServices.Architecture.X64 || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_CONTEXT")))
            return false;
        var host = Environment.GetEnvironmentVariable("DOCKER_HOST");
        if (!string.IsNullOrEmpty(host)) return host.StartsWith("unix:///", StringComparison.Ordinal) && host.Length > "unix:///".Length;
        var context = await RunAsync(writing: false, ["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"], cancellationToken);
        return context.Success && context.Output.Trim() == "unix:///var/run/docker.sock";
    }

    /// <summary>Command output is kept as a bounded tail: enough to explain a failure, never a stream.</summary>
    private const int MaximumLogLines = 100;
    private const int MaximumLogLineLength = 512;

    public async Task<DockerStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(writing: false, ["version", "--format", "{{json .Server}}"], cancellationToken, CommandTimeout.Status);
        if (!result.Success)
            return new DockerStatusDto(false, ToProblemCode(result), null, null, null);

        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var root = document.RootElement;
            return new DockerStatusDto(true, "", Read(root, "Version"), Read(root, "Os"), Read(root, "Arch"));
        }
        catch (JsonException)
        {
            return new DockerStatusDto(false, "docker.api_incompatible", null, null, null);
        }
    }

    public async Task<DockerEngineProxyState?> GetProxyStateAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(writing: false, ["info", "--format", "{{json .}}"], cancellationToken);
        if (!result.Success) return null;
        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var root = document.RootElement;
            return new DockerEngineProxyState(Read(root, "HttpProxy"), Read(root, "HttpsProxy"), Read(root, "NoProxy"));
        }
        catch (JsonException) { return null; }
    }

    public async Task<IReadOnlyList<DockerContainerDto>> ListContainersAsync(CancellationToken cancellationToken = default)
        => (await RunTableAsync(["ps", "-a", "--no-trunc", "--format", "{{.ID}}\t{{.Names}}\t{{.Image}}\t{{.State}}\t{{.Status}}"], cancellationToken, 5))
            .Select(row => new DockerContainerDto(row[0], row[1], row[2], row[3], row[4])).ToArray();

    public async Task<IReadOnlyList<DockerImageDto>> ListImagesAsync(CancellationToken cancellationToken = default)
        => (await RunTableAsync(["image", "ls", "--no-trunc", "--format", "{{.ID}}\t{{.Repository}}\t{{.Tag}}\t{{.Size}}\t{{.CreatedSince}}"], cancellationToken, 5))
            .Select(row => new DockerImageDto(row[0], row[1], row[2], row[3], row[4])).ToArray();

    public async Task<DockerImageIdentity?> InspectImageAsync(string imageReference, CancellationToken cancellationToken = default)
    {
        if (!IsImageReference(imageReference)) return null;
        var result = await RunAsync(writing: false, ["image", "inspect", "--format", "{{json .}}", imageReference], cancellationToken);
        if (!result.Success) return null;
        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var image = document.RootElement;
            var digests = image.TryGetProperty("RepoDigests", out var values) && values.ValueKind == JsonValueKind.Array
                ? values.EnumerateArray().Select(value => value.GetString() ?? string.Empty).ToArray() : [];
            return new DockerImageIdentity(Read(image, "Id"), Read(image, "Os"), Read(image, "Architecture"), digests);
        }
        catch (JsonException) { return null; }
    }

    public async Task<IReadOnlyList<DockerNetworkDto>> ListNetworksAsync(CancellationToken cancellationToken = default)
        => (await RunTableAsync(["network", "ls", "--no-trunc", "--format", "{{.ID}}\t{{.Name}}\t{{.Driver}}\t{{.Scope}}"], cancellationToken, 4))
            .Select(row => new DockerNetworkDto(row[0], row[1], row[2], row[3])).ToArray();

    public async Task<IReadOnlyList<DockerVolumeDto>> ListVolumesAsync(CancellationToken cancellationToken = default)
        => (await RunTableAsync(["volume", "ls", "--format", "{{.Name}}\t{{.Driver}}\t{{.Mountpoint}}"], cancellationToken, 3))
            .Select(row => new DockerVolumeDto(row[0], row[1], row[2])).ToArray();

    public async Task<DockerContainerDetailsDto?> GetContainerAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!IsContainerId(id)) return null;
        var result = await RunAsync(writing: false, ["container", "inspect", id, "--format", "{{json .}}"], cancellationToken);
        if (!result.Success) return null;
        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var root = document.RootElement;
            var config = Object(root, "Config");
            var state = Object(root, "State");
            var hostConfig = Object(root, "HostConfig");
            var networkSettings = Object(root, "NetworkSettings");
            var restart = Object(hostConfig, "RestartPolicy");
            var ports = networkSettings.ValueKind == JsonValueKind.Object && networkSettings.TryGetProperty("Ports", out var portMap) && portMap.ValueKind == JsonValueKind.Object
                ? portMap.EnumerateObject().Select(port => $"{port.Name} → {PortBindings(port.Value)}").ToArray() : [];
            var mounts = root.TryGetProperty("Mounts", out var mountList) && mountList.ValueKind == JsonValueKind.Array
                ? mountList.EnumerateArray().Select(mount => $"{Read(mount, "Source")} → {Read(mount, "Destination")}{(ReadBoolean(mount, "RW") ? string.Empty : " (ro)")}").ToArray() : [];
            var networks = networkSettings.ValueKind == JsonValueKind.Object && networkSettings.TryGetProperty("Networks", out var networkMap) && networkMap.ValueKind == JsonValueKind.Object
                ? networkMap.EnumerateObject().Select(network => network.Name).ToArray() : [];
            var environment = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("Env", out var environmentValues) && environmentValues.ValueKind == JsonValueKind.Array
                ? environmentValues.EnumerateArray().Select(value => value.GetString() ?? string.Empty).ToArray() : [];
            var labels = ReadLabels(config);
            return new DockerContainerDetailsDto(
                Read(root, "Id"), Read(root, "Name").TrimStart('/'), Read(config, "Image"), Read(root, "Created"),
                Read(state, "Status"), Read(state, "Status"), Join(root, "Path", "Args"), Read(config, "WorkingDir"), Read(restart, "Name"),
                ports, mounts, networks, environment, labels, Read(root, "Image"));
        }
        catch (JsonException) { return null; }
    }

    public async Task<DockerOperationResult> ApplyContainerActionAsync(string containerId, string action, DockerContainerActionRequest request, CancellationToken cancellationToken = default)
    {
        if (!IsContainerId(containerId) || !AllowedActions.TryGetValue(action, out var command))
            return new DockerOperationResult(false, "docker.validation_failed");
        if ((action == "delete" || action == "stop" && request.Force) && !request.Confirmed)
            return new DockerOperationResult(false, "docker.confirmation_required");

        var arguments = new List<string> { command };
        switch (action)
        {
            case "delete" when request.Force:
                arguments.Add("--force");
                break;
            case "stop" when request.Force:
                arguments.Add("--time=0");
                break;
        }

        arguments.Add(containerId);
        return ToOperationResult(await RunAsync(writing: true, arguments, cancellationToken));
    }

    public async Task<DockerOperationResult> PullImageAsync(DockerImageOperationRequest request, string? resolvedImageReference = null, CancellationToken cancellationToken = default, Action<string>? onOutput = null)
    {
        var imageReference = resolvedImageReference ?? request.ImageReference;
        if (!IsImageReference(request.ImageReference) || !IsImageReference(imageReference)) return new DockerOperationResult(false, "docker.validation_failed");
        return ToOperationResult(await RunAsync(writing: true, ["pull", imageReference], cancellationToken, CommandTimeout.LongRunning, onOutput));
    }

    public async Task<DockerContainerCreation> CreateContainerAsync(DockerContainerCreateRequest request, CancellationToken cancellationToken = default)
    {
        var ports = request.Ports ?? [];
        var environment = request.Environment ?? [];
        var mounts = request.Mounts ?? [];
        var labels = request.Labels ?? [];
        var resources = request.Resources;
        var logOptions = resources?.LogOptions ?? [];
        if (!IsContainerId(request.Name) || !IsImageReference(request.Image) || request.Arguments.Count > 64 || request.Arguments.Any(argument => !IsOptionValue(argument)) ||
            ports.Count > 32 || environment.Count > 64 || mounts.Count > 32 || labels.Count > 32 ||
            ports.Any(port => !IsOptionValue(port)) || environment.Any(variable => !IsOptionValue(variable)) || mounts.Any(mount => !IsOptionValue(mount)) ||
            labels.Any(label => !IsLabel(label)) || logOptions.Count > 8 || logOptions.Any(option => !IsLogOption(option)) ||
            resources is { CpuCores: <= 0 or > 1024 } || resources is { MemoryBytes: <= 0 or > 1L << 42 } || resources is { PidsLimit: <= 0 or > 1048576 } ||
            resources is { LogDriver: { Length: > 0 } driver } && !AllowedLogDrivers.Contains(driver) ||
            request.Network is { Length: > 0 } network && !IsContainerId(network) ||
            request.RestartPolicy is { Length: > 0 } restartPolicy && !AllowedRestartPolicies.Contains(restartPolicy))
            return new DockerContainerCreation(null, "docker.validation_failed");

        var arguments = new List<string> { "create", "--name", request.Name };
        if (Reinstall != null)
        {
            if (!Reinstall.Begin(request)) throw new InvalidOperationException("Invalid deployment create target.");
            arguments.Add("--pull=never");
        }
        foreach (var port in ports) { arguments.Add("--publish"); arguments.Add(port); }
        foreach (var variable in environment) { arguments.Add("--env"); arguments.Add(variable); }
        foreach (var mount in mounts) { arguments.Add("--volume"); arguments.Add(mount); }
        foreach (var label in labels) { arguments.Add("--label"); arguments.Add(label); }
        if (!string.IsNullOrWhiteSpace(request.Network)) { arguments.Add("--network"); arguments.Add(request.Network); }
        if (!string.IsNullOrWhiteSpace(request.RestartPolicy)) { arguments.Add("--restart"); arguments.Add(request.RestartPolicy); }
        if (resources?.CpuCores is { } cpuCores) { arguments.Add("--cpus"); arguments.Add(cpuCores.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)); }
        if (resources?.MemoryBytes is { } memoryBytes) { arguments.Add("--memory"); arguments.Add(memoryBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        if (resources?.PidsLimit is { } pidsLimit) { arguments.Add("--pids-limit"); arguments.Add(pidsLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        if (resources?.LogDriver is { Length: > 0 } logDriver) { arguments.Add("--log-driver"); arguments.Add(logDriver); }
        foreach (var logOption in logOptions) { arguments.Add("--log-opt"); arguments.Add(logOption); }
        arguments.Add(request.Image);
        arguments.AddRange(request.Arguments);
        var result = await RunAsync(writing: true, arguments, cancellationToken);
        var receipt = result.Success
            ? DockerContainerCreation.FromOutput(result.Output)
            : new DockerContainerCreation(null, ToProblemCode(result), result.TimedOut || cancellationToken.IsCancellationRequested);
        if (receipt.Success) Reinstall?.Bind(receipt.ContainerId!);
        return receipt;
    }

    public async Task<DockerOperationResult> UpdateContainerAsync(string id, DockerContainerUpdateRequest request, CancellationToken cancellationToken = default)
    {
        if (!IsContainerId(id) || !IsContainerId(request.Name))
            return new DockerOperationResult(false, "docker.validation_failed");

        // Rename is Docker's only safe in-place identity edit. Changing image, ports, mounts,
        // or environment requires an explicit replacement workflow rather than a hidden
        // destructive recreation.
        return ToOperationResult(await RunAsync(writing: true, ["rename", id, request.Name], cancellationToken));
    }

    public async Task<DockerNetworkDetailsDto?> GetNetworkAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!IsContainerId(id)) return null;
        var result = await RunAsync(writing: false, ["network", "inspect", id, "--format", "{{json .}}"], cancellationToken);
        if (!result.Success) return null;
        try
        {
            using var document = JsonDocument.Parse(result.Output); var root = document.RootElement;
            if (!root.TryGetProperty("Containers", out var containerMap) || containerMap.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                throw new DockerReadException("docker.api_incompatible");
            var containers = containerMap.ValueKind == JsonValueKind.Null ? Array.Empty<string>() : containerMap.EnumerateObject().Select(property =>
                property.Value.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String
                    ? name.GetString()! : throw new DockerReadException("docker.api_incompatible")).ToArray();
            return new DockerNetworkDetailsDto(Read(root, "Id"), Read(root, "Name"), Read(root, "Driver"), Read(root, "Scope"), containers, ReadLabels(root));
        }
        catch (JsonException) { return null; }
    }

    public async Task<DockerVolumeDetailsDto?> GetVolumeAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!IsContainerId(name)) return null;
        var result = await RunAsync(writing: false, ["volume", "inspect", name, "--format", "{{json .}}"], cancellationToken);
        if (!result.Success)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.TimedOut && string.Equals(result.Error.Trim(), $"Error response from daemon: get {name}: no such volume", StringComparison.Ordinal))
                return null;
            throw new DockerReadException(ToProblemCode(result));
        }
        try
        {
            using var document = JsonDocument.Parse(result.Output); var root = document.RootElement;
            var labels = ReadLabels(root);
            return new DockerVolumeDetailsDto(Read(root, "Name"), Read(root, "Driver"), Read(root, "Mountpoint"), labels,
                await ReferencingContainersAsync(name, cancellationToken));
        }
        catch (JsonException) { throw new DockerReadException("docker.api_incompatible"); }
    }

    /// <summary>
    /// Containers that still mount this volume, running or stopped. A stopped container keeps the volume
    /// reserved, so it has to count as a reference; this is the value the operator sees before confirming.
    /// </summary>
    private async Task<IReadOnlyList<string>> ReferencingContainersAsync(string name, CancellationToken cancellationToken)
    {
        var result = await RunAsync(writing: false, ["ps", "--all", "--filter", $"volume={name}", "--format", "{{.Names}}"], cancellationToken);
        if (!result.Success) throw new DockerReadException(ToProblemCode(result));
        return [.. result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    public async Task<DockerOperationResult> CreateVolumeAsync(ManagedVolumeCreateRequest request, CancellationToken cancellationToken = default)
    {
        var labels = request.Labels ?? [];
        if (!IsContainerId(request.Name) || labels.Count > 32 || labels.Any(label => !IsLabel(label)))
            return new DockerOperationResult(false, "docker.validation_failed");
        var arguments = new List<string> { "volume", "create", "--driver", "local" };
        foreach (var label in labels) { arguments.Add("--label"); arguments.Add(label); }
        arguments.Add(request.Name);
        return ToOperationResult(await RunAsync(writing: true, arguments, cancellationToken));
    }

    public async Task<DockerOperationResult> DeleteVolumeAsync(string name, bool confirmed, CancellationToken cancellationToken = default)
    {
        if (!confirmed) return new DockerOperationResult(false, "docker.confirmation_required");
        if (!IsContainerId(name)) return new DockerOperationResult(false, "docker.validation_failed");
        // A volume still referenced by any container — running or stopped — is persistent data, not
        // leftover state. Refusing here turns a confusing Engine error into an action the operator can
        // understand, and it makes the deletion of retained data an explicit, separate decision.
        var references = await ReferencingContainersAsync(name, cancellationToken);
        if (references.Count > 0) return new DockerOperationResult(false, "docker.volume_in_use", [.. references]);
        return ToOperationResult(await RunAsync(writing: true, ["volume", "rm", name], cancellationToken));
    }

    public async Task<DockerContainerLogsDto?> GetContainerLogsAsync(string id, int tail, CancellationToken cancellationToken = default)
    {
        if (!IsContainerId(id) || tail is < 1 or > 1000) return null;
        var result = await RunAsync(writing: false, ["logs", "--timestamps", "--tail", tail.ToString(System.Globalization.CultureInfo.InvariantCulture), id], cancellationToken);
        if (!result.Success) return null;
        return ContainerLogs(result.Output, result.Error, tail);
    }

    internal static DockerContainerLogsDto ContainerLogs(string output, string error, int tail)
    {
        var lines = (output + "\n" + error).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        // docker logs --timestamps writes container stdout and stderr to separate CLI streams.
        // Its UTC timestamp prefix orders the captured lines when every line has one.
        if (lines.All(line => line.Length > 20 && char.IsAsciiDigit(line[0]) && line[4] == '-' && line[10] == 'T'))
            lines = lines.OrderBy(line => line.Split(' ', 2)[0], StringComparer.Ordinal).ToArray();
        var truncated = lines.Length >= tail || lines.Any(line => line.Length > MaximumLogLineLength);
        return new DockerContainerLogsDto(lines.TakeLast(tail).Select(line => line.Length <= MaximumLogLineLength ? line : line[..MaximumLogLineLength]).ToArray(), truncated);
    }

    public async Task<DockerContainerStatsDto?> GetContainerStatsAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!IsContainerId(id)) return null;
        var rows = await RunTableAsync(["stats", "--no-stream", "--no-trunc", "--format", "{{.ID}}\t{{.CPUPerc}}\t{{.MemUsage}}\t{{.NetIO}}\t{{.BlockIO}}", id], cancellationToken, 5);
        var row = rows.FirstOrDefault();
        return row is null ? null : new DockerContainerStatsDto(row[0], row[1], row[2], row[3], row[4]);
    }

    public async Task<DockerOperationResult> BuildDeploymentImageAsync(DeploymentImageBuild request, CancellationToken cancellationToken = default, Action<string>? onOutput = null)
    {
        if (!IsImageReference(request.ImageReference) || !IsDeploymentContext(request))
            return new DockerOperationResult(false, "docker.validation_failed");
        var arguments = new List<string> { "build", "--tag", request.ImageReference };
        if (onOutput is not null) arguments.Add("--progress=plain");
        arguments.Add(request.ContextDirectory);
        return ToOperationResult(await RunAsync(writing: true, arguments, cancellationToken, CommandTimeout.LongRunning, onOutput, carriesBuildProxy: true));
    }

    private static readonly IReadOnlyDictionary<string, string> AllowedActions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["start"] = "start", ["stop"] = "stop", ["restart"] = "restart", ["pause"] = "pause", ["unpause"] = "unpause", ["delete"] = "rm",
    };
    private static readonly HashSet<string> AllowedRestartPolicies = new(StringComparer.Ordinal)
    {
        "no", "always", "unless-stopped", "on-failure"
    };
    private static readonly HashSet<string> AllowedLogDrivers = new(StringComparer.Ordinal)
    {
        "json-file", "local", "journald", "syslog", "none"
    };

    private async Task<IReadOnlyList<string[]>> RunTableAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, int columns)
    {
        var result = await RunAsync(writing: false, arguments, cancellationToken);
        if (!result.Success) throw new DockerReadException(ToProblemCode(result));
        return ParseTable(result.Output, columns);
    }

    internal static IReadOnlyList<string[]> ParseTable(string output, int columns)
    {
        var rows = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t')).ToArray();
        if (rows.Length > 10000 || rows.Any(row => row.Length != columns || string.IsNullOrWhiteSpace(row[0])))
            throw new DockerReadException("docker.api_incompatible");
        return rows;
    }

    private async Task<CommandResult> RunAsync(bool writing, IReadOnlyList<string> arguments, CancellationToken cancellationToken, CommandTimeout commandTimeout = CommandTimeout.Standard, Action<string>? onOutput = null, bool carriesBuildProxy = false)
    {
        // The deployment coordinator normally owns an outer permit. Enforce
        // admission here too, including cleanup and direct runtime calls.
        using var admission = writing ? LocalEngineWrites.TryChange() : null;
        if (writing && admission is null) return new CommandResult(false, "", "docker.engine_busy");
        var guarded = writing && OperatingSystem.IsLinux();
        var commandName = CommandName(arguments);
        logger.LogInformation("Docker command {DockerCommand} started.", commandName);
        try
        {
            using var process = new Process { StartInfo = new ProcessStartInfo(options.ExecutablePath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true } };
            if (PinnedEndpoint != null)
            {
                if (writing && !PermitsPinnedWrite(arguments))
                    throw new InvalidOperationException("Write outside the pinned Docker operation.");
                if (writing && Lifecycle != null)
                {
                    await VerifyLifecycleAsync(cancellationToken);
                    if (!Lifecycle.Consume(arguments)) throw new InvalidOperationException("Lifecycle command already issued.");
                }
                if (writing && Reinstall != null) await Reinstall.VerifyAsync(PinnedEndpoint, arguments[0], cancellationToken);
                process.StartInfo.Environment.Remove("DOCKER_CONTEXT");
                process.StartInfo.Environment["DOCKER_HOST"] = PinnedEndpoint;
            }
            // Only a build consumes the proxy, so the preference is read for a build command alone;
            // every other command keeps running with the environment it inherited.
            var proxy = carriesBuildProxy ? await proxyResolver.ResolveAsync(cancellationToken) : null;
            if (proxy is not null) DockerBuildProxy.ApplyToEnvironment(process.StartInfo, proxy);
            var effectiveArguments = proxy is null
                ? arguments
                : [.. arguments.Take(1), .. DockerBuildProxy.ArgumentNames(proxy), .. arguments.Skip(1)];
            if (guarded)
            {
                if (string.IsNullOrWhiteSpace(options.ExecutablePath) || options.ExecutablePath[0] == '-')
                    return Complete(new CommandResult(false, "", "not_found"), commandName);
                LinuxDockerCommand.Configure(process.StartInfo, LinuxEngineLease.NativeDirectory);
            }
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var argument in effectiveArguments) process.StartInfo.ArgumentList.Add(argument);
            if (!process.Start()) return Complete(new CommandResult(false, "", "start_failed"), commandName);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(commandTimeout switch
            {
                CommandTimeout.Status => TimeSpan.FromSeconds(options.StatusCommandTimeoutSeconds),
                CommandTimeout.LongRunning => TimeSpan.FromSeconds(options.LongRunningCommandTimeoutSeconds),
                _ => TimeSpan.FromSeconds(options.CommandTimeoutSeconds)
            });
            if (guarded)
            {
                try
                {
                    if (!await LinuxDockerCommand.AdmitAsync(process, timeout.Token))
                        throw new IOException("Engine command admission failed.");
                }
                catch (Exception error) when (error is IOException or OperationCanceledException)
                {
                    TryStop(process);
                    await process.WaitForExitAsync(CancellationToken.None);
                    return Complete(new CommandResult(false, "", "start_failed",
                        TimedOut: error is OperationCanceledException && !cancellationToken.IsCancellationRequested), commandName);
                }
            }
            var outputTask = onOutput is null ? process.StandardOutput.ReadToEndAsync()
                : DockerLiveOutput.ReadAsync(process.StandardOutput, onOutput);
            var errorTask = onOutput is null ? process.StandardError.ReadToEndAsync()
                : DockerLiveOutput.ReadAsync(process.StandardError, onOutput);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                return Complete(new CommandResult(process.ExitCode == 0, await outputTask, await errorTask), commandName);
            }
            catch (OperationCanceledException)
            {
                TryStop(process);
                await process.WaitForExitAsync(CancellationToken.None);
                return Complete(new CommandResult(false, await outputTask, await errorTask, TimedOut: !cancellationToken.IsCancellationRequested), commandName);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or FileNotFoundException) { return Complete(new CommandResult(false, "", "not_found"), commandName); }
    }

    private CommandResult Complete(CommandResult result, string commandName)
    {
        if (result.Success)
            logger.LogInformation("Docker command {DockerCommand} completed successfully.", commandName);
        else
            logger.LogWarning("Docker command {DockerCommand} failed. TimedOut: {TimedOut}; stderr: {DockerError}", commandName, result.TimedOut, Diagnostic(result.Error));
        return result;
    }
    private static void TryStop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* The process exited between the checks. */ }
    }
    private static DockerOperationResult ToOperationResult(CommandResult result, bool includeLogLines = true)
    {
        var problem = result.Success ? string.Empty : ToProblemCode(result);
        if (!includeLogLines) return new DockerOperationResult(result.Success, problem);
        var lines = AllLogLines(result);
        return new DockerOperationResult(result.Success, problem, [.. lines.TakeLast(MaximumLogLines)], lines.Count > MaximumLogLines);
    }
    private static IReadOnlyList<string> AllLogLines(CommandResult result) =>
        string.Concat(result.Output, string.IsNullOrWhiteSpace(result.Output) || string.IsNullOrWhiteSpace(result.Error) ? string.Empty : Environment.NewLine, result.Error)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Length <= MaximumLogLineLength ? line : $"{line[..(MaximumLogLineLength - 3)]}...")
            .ToArray();
    private static string CommandName(IReadOnlyList<string> arguments) => string.Join(' ', arguments.Take(2));
    private static string Diagnostic(string value) => value.Length <= 4096 ? value : $"{value[..4093]}...";

    private static string Read(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? value.GetString() ?? string.Empty : string.Empty;
    private static JsonElement Object(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object ? value : default;
    private static bool ReadBoolean(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True;
    private static string Join(JsonElement config, string pathProperty, string argsProperty)
    {
        var values = new List<string>();
        var path = Read(config, pathProperty);
        if (!string.IsNullOrWhiteSpace(path)) values.Add(path);
        if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty(argsProperty, out var args) && args.ValueKind == JsonValueKind.Array)
            values.AddRange(args.EnumerateArray().Select(argument => argument.GetString() ?? string.Empty).Where(argument => !string.IsNullOrWhiteSpace(argument)));
        return string.Join(' ', values);
    }
    private static string PortBindings(JsonElement bindings) => bindings.ValueKind == JsonValueKind.Array
        ? string.Join(", ", bindings.EnumerateArray().Select(binding => $"{Read(binding, "HostIp")}:{Read(binding, "HostPort")}"))
        : string.Empty;
    private static bool IsContainerId(string value) => value.Length is >= 3 and <= 128 && !value.StartsWith('-') && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');
    internal static IReadOnlyDictionary<string, string> ReadLabels(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Labels", out var labels)
            || labels.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw new DockerReadException("docker.api_incompatible");
        return labels.ValueKind == JsonValueKind.Null ? new Dictionary<string, string>() : labels.EnumerateObject().ToDictionary(label => label.Name,
            label => label.Value.ValueKind == JsonValueKind.String ? label.Value.GetString()! : throw new DockerReadException("docker.api_incompatible"), StringComparer.Ordinal);
    }
    private static bool IsImageReference(string value) => DockerImageReference.IsValid(value);
    private static bool IsOptionValue(string value) => value.Length is >= 1 and <= 4096 && !value.Contains('\0') && !value.Any(char.IsControl);
    /// <summary>A label is a bounded <c>key=value</c> pair; it is never treated as shell text.</summary>
    private static bool IsLabel(string value) => value.Length is >= 3 and <= 256 && value.Contains('=')
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or '=' or '/' or ':' or ' ' || character is >= '\u0080' and <= '\uffff');
    private static bool IsLogOption(string value) => value.Length is >= 3 and <= 128 && value.Contains('=')
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or '=' or '/');
    internal bool IsDeploymentContext(DeploymentImageBuild request)
    {
        if (string.IsNullOrWhiteSpace(options.DeploymentBuildRoot)) return false;
        var context = new DirectoryInfo(request.ContextDirectory);
        var dockerfile = new FileInfo(Path.Combine(context.FullName, "Dockerfile"));
        return context.Parent is { } root &&
            string.Equals(root.FullName, PathSafety.Normalize(options.DeploymentBuildRoot), PathSafety.Comparison) &&
            root.Exists && !root.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            context.Exists && !context.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            dockerfile.Exists && !dockerfile.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }
    internal static bool LocalSocketUnavailable(string diagnostic)
    {
        var error = diagnostic.Trim();
        return error.StartsWith("failed to connect to the docker API at unix:///var/run/docker.sock;", StringComparison.OrdinalIgnoreCase) &&
            (error.EndsWith("dial unix /var/run/docker.sock: connect: no such file or directory", StringComparison.Ordinal) ||
             error.EndsWith("dial unix /var/run/docker.sock: connect: connection refused", StringComparison.Ordinal));
    }

    private static string ToProblemCode(CommandResult result)
    {
        if (result.Error == "docker.engine_busy") return "docker.engine_busy";
        if (result.TimedOut) return "docker.operation_timeout";
        if (string.Equals(result.Error, "not_found", StringComparison.OrdinalIgnoreCase)) return "docker.not_installed";
        if (result.Error.Contains("permission denied", StringComparison.OrdinalIgnoreCase)) return "docker.permission_denied";
        return LocalSocketUnavailable(result.Error)
            || result.Error.Contains("Cannot connect to the Docker daemon", StringComparison.OrdinalIgnoreCase)
            || result.Error.Contains("Is the docker daemon running", StringComparison.OrdinalIgnoreCase)
            || result.Error.Contains("docker_engine", StringComparison.OrdinalIgnoreCase)
            ? "docker.unavailable"
            : "docker.operation_failed";
    }
    private sealed record CommandResult(bool Success, string Output, string Error, bool TimedOut = false);
    private enum CommandTimeout { Status, Standard, LongRunning }
}

/// <summary>Local CLI settings. Only application deployment supplies a build root.</summary>
public sealed record DockerCliEngineOptions
{
    /// <summary>Host-configured Docker CLI path. Never taken from an API request.</summary>
    public string ExecutablePath { get; init; } = "docker";
    internal string? DeploymentBuildRoot { get; init; }
    /// <summary>Maximum duration for fast availability checks.</summary>
    public int StatusCommandTimeoutSeconds { get; init; } = 10;
    /// <summary>Maximum duration for regular Docker management commands.</summary>
    public int CommandTimeoutSeconds { get; init; } = 60;
    /// <summary>Maximum duration for pulls, builds and archive imports.</summary>
    public int LongRunningCommandTimeoutSeconds { get; init; } = 600;
}
