using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.EventAlerts;

namespace RelaxKonOS.Server.Docker;

// One observation per instance. A lost connection must not splice data from a replacement daemon.
internal sealed partial class LocalDockerInventoryReader : IDockerInventoryReader, IDisposable
{
    private readonly string endpoint;
    private readonly HttpClient http;
    private int disconnected;
    private bool identityTimedOut;
    private EngineResourceKind? timedOutList;
    private DockerApiHealth? catalogHealth;
    private readonly Dictionary<EngineResourceKind, long> listAttempts = [];
    internal DockerProcessStamp? DaemonProcess { get; private set; }
    private Func<bool>? currentPeer;

    private void TrackPeer(DockerProcessStamp? peer)
    {
        DaemonProcess = peer;
        currentPeer = peer?.TrackObservation(requireService: false);
    }

    private const string DesktopLinuxEngine = "npipe:////./pipe/dockerDesktopLinuxEngine";

    internal static bool Supports(string selected) =>
        OperatingSystem.IsLinux() && selected == "unix:///var/run/docker.sock" ||
        OperatingSystem.IsWindows() && selected is WindowsEngine or DesktopLinuxEngine;

    // Resolving the selected local CLI context is safe while stopped. Querying /info
    // would connect to the activation socket and can itself start the service.
    internal static async Task<DockerReadGrant?> AuthorizeServiceAsync(IDockerEngineService engine,
        Observations.ObservationScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Policy != Observations.ObservationPolicy.Docker || scope.SessionId is not Guid sid ||
            sid == Guid.Empty || scope.SubjectId == Guid.Empty || scope.DeviceId == Guid.Empty ||
            scope.WorkspaceId == Guid.Empty || engine is not DockerCliEngineService cli) return null;
        var selected = await cli.SelectedLocalEndpointAsync(ct);
        if (selected == null) throw new DockerReadException("docker.endpoint_unsupported");
        return new(scope, sid, selected, "local-docker-service");
    }

    internal static async Task<DockerReadGrant?> AuthorizeAsync(IDockerEngineService engine,
        Observations.ObservationScope scope, DockerApiHealth? health, CancellationToken ct)
    {
        var service = await AuthorizeServiceAsync(engine, scope, ct);
        if (service == null) return null;
        return service with { EngineId = await ReadEngineIdAsync(service.Endpoint, health, ct) };
    }

    internal static async Task<string> ReadEngineIdAsync(string selected, DockerApiHealth? health, CancellationToken ct)
    {
        using var reader = Open(selected, trackProcess: health != null);
        var attempt = health?.EngineInfo.Begin();
        try
        {
            using var document = await reader.GetAsync(selected, "info", ct);
            var id = Text(document.RootElement, "ID");
            if (string.IsNullOrWhiteSpace(id)) throw Invalid();
            ct.ThrowIfCancellationRequested();
            if (reader.currentPeer is { } current && attempt is long number) await health!.EngineInfo.ReportAsync(number, true, current, ct);
            ct.ThrowIfCancellationRequested();
            return id;
        }
        catch (TimeoutException) when (reader.DaemonProcess != null && !ct.IsCancellationRequested)
        {
            if (reader.currentPeer is { } current && attempt is long number) await health!.EngineInfo.ReportAsync(number, false, current, ct);
            throw;
        }
    }

    internal static async Task<DockerInventorySnapshot> ObserveAsync(DockerReadGrant grant, DockerApiHealth? health,
        Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        using var reader = Open(grant.Endpoint, trackProcess: health != null);
        return await reader.ObserveInventoryAsync(grant, health, current, ct);
    }

    private async Task<DockerInventorySnapshot> ObserveInventoryAsync(DockerReadGrant grant, DockerApiHealth? health,
        Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        catalogHealth = health;
        var infoAttempt = health?.EngineInfo.Begin();
        var attempt = health?.Inventory.Begin();
        var snapshot = await new DockerEngineObservation(this, TimeProvider.System).ObserveAsync(grant, ct, null, current);
        ct.ThrowIfCancellationRequested();
        if (currentPeer is { } peer && infoAttempt is long info && attempt is long number)
        {
            // Both identity checks bracket one batch. A rejected or changed identity
            // cannot establish recovery, even when the first /info succeeded.
            var complete = snapshot.Resources.Summary.Outcome == ObservationOutcome.Complete;
            if (identityTimedOut || complete)
                await health!.EngineInfo.ReportAsync(info, !identityTimedOut, peer, ct);
            ct.ThrowIfCancellationRequested();
            // Timeouts may surface as an incomplete snapshot after the single connection is lost.
            // Other incomplete reads are inconclusive and must not resolve an existing incident.
            if (timedOutList.HasValue) await health!.Inventory.ReportAsync(number, false, peer, ct);
            else if (complete)
                await health!.Inventory.ReportAsync(number, true, peer, ct);

            // Only the failed GET speaks for its list. For recovery require the
            // validated batch and both matching daemon identities. A detail
            // request timing out is not evidence that a list request stalled.
            foreach (var (kind, listAttempt) in listAttempts)
            {
                ct.ThrowIfCancellationRequested();
                if (timedOutList == kind || complete)
                    await health!.ListFor(kind).ReportAsync(listAttempt, timedOutList != kind, peer, ct);
            }
            ct.ThrowIfCancellationRequested();
        }
        return snapshot;
    }

    // Single-endpoint probes never open a second connection or request a resource list.
    internal static Task<bool?> ProbeLocalInfoAsync(CancellationToken ct) =>
        ProbeLocalAsync("info", row => !string.IsNullOrWhiteSpace(Text(row, "ID")), ct);

    internal static Task<bool?> ProbeLocalVersionAsync(CancellationToken ct) =>
        ProbeLocalAsync("version", IsEngineVersion, ct);

    internal static bool IsEngineVersion(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object ||
            !row.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.String ||
            version.GetString() is not { Length: > 0 and <= 128 } value ||
            string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) ||
            !row.TryGetProperty("ApiVersion", out var api) || api.ValueKind != JsonValueKind.String ||
            api.GetString() is not { Length: > 0 and <= 16 } number) return false;
        return Version.TryParse(number, out var parsed) && parsed.Major > 0 && parsed.Build == -1 &&
            parsed.ToString(2) == number;
    }

    // The built-in null network needs no user-selected ID, container details or /info request.
    internal static Task<bool?> ProbeLocalNetworkInspectAsync(CancellationToken ct) =>
        ProbeLocalAsync("networks/none", IsNullNetwork, ct);

    internal static bool IsNullNetwork(JsonElement row) =>
        Text(row, "Name") == "none" && Text(row, "Driver") == "null" && Text(row, "Scope") == "local" &&
        Text(row, "Id") is { Length: 64 } id && id.All(char.IsAsciiHexDigitLower);

    internal static Task<bool?> ProbeResourceAsync(DockerResourceProbe probe, CancellationToken ct) =>
        ProbeLocalAsync((reader, token) => reader.CheckResourceAsync(probe, token), ct);

    internal Task<bool?> CheckResourceAsync(DockerResourceProbe probe, CancellationToken ct) =>
        probe.ExpectsEmptyLogStream ? CheckEmptyLogsAsync(probe.Path, ct) : CheckEndpointAsync(probe.Path, probe.Accepts, ct);

    // tail=0 and follow=false should produce an empty, finite Docker stream.
    // A successful header alone is insufficient. Never buffer or persist log lines.
    private async Task<bool?> CheckEmptyLogsAsync(string path, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(http.Timeout);
        try
        {
            using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            ct.ThrowIfCancellationRequested();
            var headers = response.Content.Headers;
            if (response.StatusCode != HttpStatusCode.OK || headers.ContentLength is > 0 ||
                headers.ContentEncoding.Count != 0 || headers.ContentType?.MediaType is not
                    ("application/vnd.docker.raw-stream" or "application/vnd.docker.multiplexed-stream"))
                return null;
            await using var body = await response.Content.ReadAsStreamAsync(budget.Token);
            var count = await body.ReadAsync(new byte[1], budget.Token);
            budget.Token.ThrowIfCancellationRequested();
            return count == 0 ? true : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    internal static Task<bool?> ProbeLocalPingAsync(CancellationToken ct) =>
        ProbeLocalAsync(static (reader, token) => reader.CheckPingAsync(token), ct);

    // Match the Git build responder's unversioned HEAD. No body, inventory or CLI required.
    internal async Task<bool?> CheckPingAsync(CancellationToken ct)
    {
        using var ping = new HttpRequestMessage(HttpMethod.Head, "/_ping");
        try
        {
            using var response = await http.SendAsync(ping, HttpCompletionOption.ResponseHeadersRead, ct);
            ct.ThrowIfCancellationRequested();
            return response.Version == HttpVersion.Version11 && response.StatusCode == HttpStatusCode.OK ? true : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    private static Task<bool?> ProbeLocalAsync(string path, Func<JsonElement, bool> validate, CancellationToken ct) =>
        ProbeLocalAsync((reader, token) => reader.CheckEndpointAsync(path, validate, token), ct);

    private static async Task<bool?> ProbeLocalAsync(
        Func<LocalDockerInventoryReader, CancellationToken, Task<bool?>> probe, CancellationToken ct)
    {
        var local = OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock";
        var expected = DockerProcessStamp.RunningService();
        if (expected == null) return null;
        using var reader = Open(local, trackProcess: true, expected);
        var healthy = await probe(reader, ct);
        return reader.DaemonProcess == expected && DockerProcessStamp.RunningService() == expected ? healthy : null;
    }

    private async Task<bool?> CheckEndpointAsync(string path, Func<JsonElement, bool> validate, CancellationToken ct)
    {
        try
        {
            using var document = await GetAsync(endpoint, path, ct);
            return validate(document.RootElement) ? true : null;
        }
        catch (TimeoutException) when (!ct.IsCancellationRequested) { return false; }
    }

    // No interactive grant or resource keys. Only a health result can leave the probe.
    internal static Task<bool?> ProbeLocalInventoryAsync(CancellationToken ct,
        Func<CancellationToken, Task<bool>> stillOwner) =>
        ProbeLocalAsync((reader, token) => reader.CheckInventoryAsync(token, stillOwner), ct);

    internal static Task<bool?> ProbeLocalListAsync(EngineResourceKind kind, CancellationToken ct) =>
        ProbeLocalAsync((reader, token) => reader.CheckListAsync(kind, token), ct);

    internal async Task<bool?> CheckListAsync(EngineResourceKind kind, CancellationToken ct)
    {
        try
        {
            var rows = await ReadRowsAsync(endpoint, kind, null, ct);
            DockerEngineObservation.ValidateListHealth(kind, rows, ct);
            return true;
        }
        catch (TimeoutException) when (timedOutList == kind && !ct.IsCancellationRequested) { return false; }
    }

    internal async Task<bool?> CheckInventoryAsync(CancellationToken ct,
        Func<CancellationToken, Task<bool>>? stillOwner = null)
    {
        var engine = await ReadIdAsync(endpoint, ct);
        if (string.IsNullOrWhiteSpace(engine)) return null;
        foreach (var kind in Enum.GetValues<EngineResourceKind>())
        {
            // The previous response may have crossed a Core handoff. Do not send
            // another request on that connection once the standby lost ownership.
            if (stillOwner != null && !await stillOwner(ct)) return null;
            if (await CheckListAsync(kind, ct) is not true) return false;
        }
        if (stillOwner != null && !await stillOwner(ct)) return null;
        return await ReadIdAsync(endpoint, ct) == engine ? true : null;
    }

    internal static LocalDockerInventoryReader Open(string endpoint, bool trackProcess = false)
        => Open(endpoint, trackProcess, null);

    private static LocalDockerInventoryReader Open(string endpoint, bool trackProcess, DockerProcessStamp? expected)
    {
        if (OperatingSystem.IsLinux() && endpoint == "unix:///var/run/docker.sock")
        {
            LocalDockerInventoryReader? reader = null;
            reader = new(endpoint, async ct =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    if (expected != null && DockerProcessStamp.RunningService() != expected) throw new IOException();
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint("/var/run/docker.sock"), ct);
                    if (trackProcess) reader!.TrackPeer(DockerProcessStamp.Capture(socket));
                    if (expected != null && reader!.DaemonProcess != expected) throw new IOException();
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }, localProbe: expected != null);
            return reader;
        }
        if (OperatingSystem.IsWindows() && (endpoint == WindowsEngine || endpoint == DesktopLinuxEngine && expected == null))
        {
            LocalDockerInventoryReader? reader = null;
            reader = new(endpoint, async ct =>
            {
                var pipe = new NamedPipeClientStream(".", endpoint == DesktopLinuxEngine ? "dockerDesktopLinuxEngine" : "docker_engine", PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                try
                {
                    if (expected != null && DockerProcessStamp.RunningService() != expected) throw new IOException();
                    await pipe.ConnectAsync(ct);
                    if (trackProcess) reader!.TrackPeer(DockerProcessStamp.CaptureWindows(pipe.SafePipeHandle));
                    // Never send even the first GET to Desktop, a proxy or a different service generation.
                    if (expected != null && reader!.DaemonProcess != expected) throw new IOException();
                    return pipe;
                }
                catch { pipe.Dispose(); throw; }
            }, localProbe: expected != null);
            return reader;
        }
        throw new NotSupportedException();
    }

    internal LocalDockerInventoryReader(string endpoint, Func<CancellationToken, ValueTask<Stream>> connect,
        bool localProbe = false, Func<bool>? currentPeer = null)
    {
        this.endpoint = endpoint;
        this.currentPeer = currentPeer;
        int opened = 0;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, MaxConnectionsPerServer = 1,
            ConnectCallback = (_, ct) =>
            {
                if (Interlocked.Exchange(ref opened, 1) != 0)
                {
                    Interlocked.Exchange(ref disconnected, 1);
                    throw new IOException("Engine connection changed.");
                }
                return connect(ct);
            }
        };
        // Local probes discard the connection after an inconclusive response.
        // Do not drain an unexpected stream (in particular, container logs).
        if (localProbe) handler.MaxResponseDrainSize = 0;
        http = new(handler)
        {
            BaseAddress = new("http://localhost/v1.47/"),
            MaxResponseContentBufferSize = 16 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public void Dispose() => http.Dispose();

    private async Task<JsonDocument> GetAsync(string selected, string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (endpoint != selected) throw new UnauthorizedAccessException();
        if (Volatile.Read(ref disconnected) != 0) throw new IOException();
        try
        {
            // A rejected request is inconclusive even if the error body never finishes.
            // ResponseHeadersRead requires our own shared deadline and buffer limit for a 200 body.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(http.Timeout);
            using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            ct.ThrowIfCancellationRequested();
            if (response.StatusCode != HttpStatusCode.OK) throw new DockerReadException("docker.read_failed");
            await response.Content.LoadIntoBufferAsync(http.MaxResponseContentBufferSize, budget.Token);
            return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(budget.Token),
                new JsonDocumentOptions { MaxDepth = 48, AllowDuplicateProperties = false });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (path == "info") identityTimedOut = true;
            throw new TimeoutException();
        }
        catch (HttpRequestException) { throw new DockerReadException("docker.connection_failed"); }
    }

    public Task<string> EngineIdAsync(DockerReadGrant grant, CancellationToken ct) => ReadIdAsync(grant.Endpoint, ct);

    private async Task<string> ReadIdAsync(string selected, CancellationToken ct)
    {
        using var doc = await GetAsync(selected, "info", ct);
        return Text(doc.RootElement, "ID");
    }

    public Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind,
        Func<Task> requireCurrent, CancellationToken ct) =>
        ReadRowsAsync(grant.Endpoint, kind, requireCurrent, ct);

    private async Task<IReadOnlyList<EngineFact>> ReadRowsAsync(string selected, EngineResourceKind kind,
        Func<Task>? requireCurrent, CancellationToken ct)
    {
        var path = kind switch
        {
            EngineResourceKind.Container => "containers/json?all=1",
            EngineResourceKind.Image => "images/json?all=1",
            EngineResourceKind.Network => "networks",
            EngineResourceKind.Volume => "volumes",
            _ => throw new NotSupportedException()
        };
        if (catalogHealth != null) listAttempts.Add(kind, catalogHealth.ListFor(kind).Begin());
        JsonDocument response;
        try { response = await GetAsync(selected, path, ct); }
        catch (TimeoutException) when (!ct.IsCancellationRequested)
        {
            timedOutList = kind;
            throw;
        }
        using var doc = response;
        var rows = doc.RootElement;
        if (kind == EngineResourceKind.Volume)
        {
            if (Field(rows, "Warnings").ValueKind != JsonValueKind.Null && Array(Field(rows, "Warnings")).Any())
                throw Invalid();
            rows = Field(rows, "Volumes");
            if (rows.ValueKind == JsonValueKind.Null) return [];
        }
        using var details = CancellationTokenSource.CreateLinkedTokenSource(ct);
        details.CancelAfter(http.Timeout);
        var result = new List<EngineFact>();
        foreach (var row in Array(rows))
        {
            ct.ThrowIfCancellationRequested();
            EngineFact fact = kind switch
            {
                EngineResourceKind.Container => await ContainerAsync(row, requireCurrent, details.Token, ct),
                EngineResourceKind.Image => Image(row),
                EngineResourceKind.Network => new(kind, Text(row, "Name"), Text(row, "Id"), "",
                    Text(row, "Driver"), Text(row, "Scope")),
                EngineResourceKind.Volume => new(kind, Text(row, "Name"), "", "", Text(row, "Driver"),
                    Text(row, "Scope"), Text(row, "CreatedAt"), VolumeIdentity: VolumeIdentity(row)),
                _ => throw Invalid()
            };
            catalog?.Add(fact, row);
            result.Add(fact);
        }
        return result;
    }

    private static ComposeVolumeIdentity? VolumeIdentity(JsonElement row)
    {
        if (!row.TryGetProperty("Options", out var options) ||
            options.ValueKind != JsonValueKind.Null &&
                (options.ValueKind != JsonValueKind.Object || options.EnumerateObject().Any()) ||
            !row.TryGetProperty("Labels", out var labels) || labels.ValueKind != JsonValueKind.Object ||
            !labels.TryGetProperty("com.docker.compose.project", out var project) ||
            !labels.TryGetProperty("com.docker.compose.volume", out var key)) return null;
        return new(Value(project), Value(key));
    }

    private static EngineFact Image(JsonElement row)
    {
        var id = Text(row, "Id");
        var tags = Field(row, "RepoTags");
        string[] names = tags.ValueKind == JsonValueKind.Null ? [] :
            Array(tags).Select(Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new(EngineResourceKind.Image, names.Length == 0 ? id : string.Join(", ", names), id, "");
    }

    private static string ContainerName(JsonElement row)
    {
        var names = Array(Field(row, "Names")).Select(Value).Select(n => n.TrimStart('/'))
            .Where(n => !n.Contains('/')).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length != 1 || string.IsNullOrWhiteSpace(names[0])) throw Invalid();
        return names[0];
    }

    private static string ContainerImageId(JsonElement row)
    {
        var image = Text(row, "ImageID");
        if (DockerResourceCatalog.IsFullId(image)) return "sha256:" + image;
        if (!image.StartsWith("sha256:", StringComparison.Ordinal) || !DockerResourceCatalog.IsFullId(image[7..]))
            throw Invalid();
        return image;
    }

    private async Task<EngineFact> ContainerAsync(JsonElement row, Func<Task>? requireCurrent,
        CancellationToken detailBudget, CancellationToken ct)
    {
        var name = ContainerName(row);
        var labels = Field(row, "Labels");
        if (labels.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw Invalid();
        string Label(string suffix) => labels.ValueKind == JsonValueKind.Object &&
            labels.TryGetProperty("com.docker.compose." + suffix, out var value) ? Value(value) : "";
        var hint = new ComposeHint(Label("project"), Label("project.working_dir"),
            Label("project.config_files"), Label("service"));
        var mounts = Array(Field(row, "Mounts")).Select(m =>
        {
            var type = Text(m, "Type");
            var rw = Field(m, "RW");
            if (rw.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
            return new EngineMount(type, type switch
            {
                "volume" => Text(m, "Name"),
                "bind" => Text(m, "Source"),
                "tmpfs" => "",
                _ => throw Invalid()
            }, Text(m, "Destination"), rw.GetBoolean());
        }).ToArray();
        EngineFact Fact(IReadOnlyList<EnginePort>? ports) =>
            new(EngineResourceKind.Container, name, Text(row, "Id"), Text(row, "State"),
                Mounts: mounts, ImageId: ContainerImageId(row), Ports: ports,
                Compose: hint is { Project: "", WorkingDirectory: "", OrderedFiles: "", Service: "" } ? null : hint);

        // Desktop also returns null for running containers on a Compose network.
        // A null list alone cannot establish absence of published or configured ports.
        var bindings = Field(row, "Ports");
        if (bindings.ValueKind == JsonValueKind.Null)
        {
            var mode = Text(Field(row, "HostConfig"), "NetworkMode");
            if (mode != "none")
            {
                var id = Text(row, "Id");
                if (!DockerResourceCatalog.IsFullId(id) || Text(row, "State") != "running" ||
                    string.IsNullOrWhiteSpace(mode) || mode == "host" || mode.StartsWith("container:", StringComparison.Ordinal))
                    throw Invalid();
                if (requireCurrent == null)
                {
                    // Background probes are authorized for the list alone. A running
                    // attachment proves this is a populated summary, not an empty port set.
                    var networks = Field(Field(row, "NetworkSettings"), "Networks");
                    var attachment = Field(networks, mode);
                    if (!DockerResourceCatalog.IsFullId(Text(attachment, "NetworkID")) ||
                        !DockerResourceCatalog.IsFullId(Text(attachment, "EndpointID"))) throw Invalid();
                    return Fact(null);
                }
                await requireCurrent();
                try
                {
                    using var inspect = await GetAsync(endpoint, $"containers/{id}/json", detailBudget);
                    VerifyEmptyPorts(inspect.RootElement, id, name, mode);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Invalid(); }
            }
        }
        IEnumerable<JsonElement> portRows = bindings.ValueKind == JsonValueKind.Null ? [] : Array(bindings);
        var ports = portRows.Select(port =>
        {
            var target = Field(port, "PrivatePort");
            if (target.ValueKind != JsonValueKind.Number || !target.TryGetInt32(out var number)) throw Invalid();
            int? published = null;
            if (port.TryGetProperty("PublicPort", out var value))
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var host)) throw Invalid();
                published = host;
            }
            return new EnginePort(Text(port, "Type"), number,
                port.TryGetProperty("IP", out var address) ? Value(address) : "", published);
        }).ToArray();
        return Fact(ports);
    }

    private static DockerReadException Invalid() => new("docker.invalid_inventory");
    private static void VerifyEmptyPorts(JsonElement inspect, string id, string name, string mode)
    {
        static bool Empty(JsonElement value) => value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any();
        var host = Field(inspect, "HostConfig");
        var configured = Field(host, "PortBindings");
        if (Text(inspect, "Id") != id || Text(inspect, "Name") != "/" + name ||
            Text(Field(inspect, "State"), "Status") != "running" || Text(host, "NetworkMode") != mode ||
            Field(host, "PublishAllPorts").ValueKind != JsonValueKind.False ||
            configured.ValueKind != JsonValueKind.Null && !Empty(configured) ||
            !Empty(Field(Field(inspect, "NetworkSettings"), "Ports"))) throw Invalid();
    }

    private static JsonElement Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var field) ? field : throw Invalid();
    private static JsonElement.ArrayEnumerator Array(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw Invalid();
    private static string Value(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= 4096 } text &&
        !text.Any(char.IsControl) ? text : throw Invalid();
    private static string Text(JsonElement row, string key) => Value(Field(row, key));
}
