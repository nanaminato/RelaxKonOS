using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Server.Docker;

internal sealed class CatalogComposeInventory(CatalogUpdateEngine engine)
{
    private WebApplication host = null!;
    internal RelaxKonOS.Server.ApplicationDeployments.ApplicationVolumeRecord? RetentionMount { get; set; }
    internal object[] ExtraMounts { get; set; } = [];
    internal string Platform { get; set; } = "linux";
    internal string EngineId { get; set; } = "fixture-daemon";
    internal Action? BeforeContainerList { get; set; }

    internal Task<LocalDockerInventoryReader> OpenAsync(CancellationToken ct) => Task.FromResult(Open());

    internal string? SystemEngineId { get; set; }

    internal LocalDockerInventoryReader OpenSystem()
    {
        if (SystemEngineId != null) EngineId = SystemEngineId;
        return Open();
    }

    private LocalDockerInventoryReader Open()
    {
        var address = new Uri(host.Urls.Single());
        async ValueTask<Stream> Connect(CancellationToken token)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address.Host, address.Port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
        return new LocalDockerInventoryReader("fixture", Connect);
    }

    internal void Map(WebApplication app)
    {
        host = app;
        var stopped = new HashSet<string>();
        var networkId = new string('c', 64);
        var detached = false;
        app.MapPost("/v1.47/containers/{id}/stop", (string id) =>
        {
            engine.ComposeCommands.Add("stop " + id);
            return stopped.Add(id) ? Results.NoContent() : Results.Conflict();
        });
        app.MapDelete("/v1.47/containers/{id}", (string id, HttpContext context) =>
        {
            engine.ComposeCommands.Add("remove " + id);
            var row = engine.Containers.Values.Single(c => c.Id == id);
            return !context.Request.Query.Any() && stopped.Remove(id) && engine.Containers.Remove(row.Name)
                ? Results.NoContent() : Results.Conflict();
        });
        app.MapDelete("/v1.47/networks/{id}", (string id) =>
        {
            engine.ComposeCommands.Add("network " + id);
            detached = id == networkId && engine.Containers.Count == 0;
            return detached ? Results.NoContent() : Results.Conflict();
        });
        app.MapDelete("/v1.47/volumes/{name}", (string name, HttpContext context) =>
        {
            engine.ComposeCommands.Add("volume " + name);
            LocalEngineWriteChecks.DenyBuild();
            if (context.Request.Query.Any() || engine.Volume?.Name != name || engine.Containers.Count != 0)
                return Results.Conflict();
            engine.Volume = null;
            return Results.NoContent();
        });
        app.MapGet("/v1.47/{**path}", (string path) =>
        {
            var network = engine.Network!;
            var volume = engine.Volume!;
            var containers = engine.Containers.Values;
            if (containers.Count != 0) detached = false;
            object result;
            if (path == "info") result = new { ID = EngineId, OSType = Platform, Architecture = "x86_64", SystemTime = "2026-12-01T00:00:00Z" };
            else if (engine.RetentionContainer is { } original && RetentionMount is { } mount &&
                path == $"containers/{original.Id}/json")
                result = new
                {
                    original.Id, Name = "/" + original.Name, Config = new { original.Labels },
                    Mounts = new object[] { new { Type = "volume", volume.Driver, volume.Name, Destination = mount.ContainerPath,
                        RW = !mount.ReadOnly, Source = volume.Mountpoint } }.Concat(ExtraMounts).ToArray()
                };
            else if (path == "networks")
                result = detached ? System.Array.Empty<object>() : new object[] { new { Id = networkId, network.Name, network.Labels } };
            else if (path == "containers/json")
            {
                BeforeContainerList?.Invoke();
                result = containers.Select(c => new { c.Id, Names = new[] { "/" + c.Name }, c.Labels, Mounts = System.Array.Empty<object>() });
            }
            else if (network != null && path == "networks/" + network.Name)
                result = new
                {
                    Id = networkId, network.Name, network.Driver, network.Scope, network.Labels,
                    Containers = containers.ToDictionary(x => x.Id, x => new { x.Name })
                };
            else if (path.StartsWith("volumes/", StringComparison.Ordinal) && volume == null)
                return Results.NotFound();
            else if (path == "volumes" || path == "volumes/" + volume.Name)
            {
                var item = new
                {
                    volume.Name, volume.Driver, volume.Labels, volume.Mountpoint, Scope = "local",
                    Options = (object?)null, CreatedAt = engine.ComposeCreated
                };
                result = path == "volumes" ? new { Volumes = new[] { item } } : item;
            }
            else
            {
                var row = containers.Single(x => path == $"containers/{x.Id}/json");
                result = new
                {
                    row.Id, Name = "/" + row.Name, Image = row.ImageId, Config = new { row.Image, row.Labels },
                    State = new { Status = row.State },
                    NetworkSettings = new { Networks = new Dictionary<string, object> { [network.Name] = new { NetworkID = networkId } } },
                    Mounts = volume.UsedBy.Contains(row.Name) ? new object[] { new
                    {
                        Type = "volume", volume.Driver, volume.Name, Destination = "/var/lib/postgresql/data",
                        RW = engine.ComposeWritable, Source = volume.Mountpoint
                    } } : []
                };
            }
            return Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(result), "application/json");
        });
    }
}
