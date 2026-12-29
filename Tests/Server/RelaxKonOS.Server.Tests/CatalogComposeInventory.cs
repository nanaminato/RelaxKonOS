using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Server.Docker;

internal sealed class CatalogComposeInventory(CatalogUpdateEngine engine)
{
    private WebApplication host = null!;

    internal Task<LocalDockerInventoryReader> OpenAsync(CancellationToken ct)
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
        return Task.FromResult(new LocalDockerInventoryReader("fixture", Connect));
    }

    internal void Map(WebApplication app)
    {
        host = app;
        app.MapGet("/v1.47/{**path}", (string path) =>
        {
            var network = engine.Network!;
            var volume = engine.Volume!;
            var networkId = new string('c', 64);
            var containers = engine.Containers.Values;
            object result;
            if (path == "info") result = new { ID = "fixture-daemon" };
            else if (path == "networks/" + network.Name)
                result = new
                {
                    Id = networkId, network.Name, network.Driver, network.Scope, network.Labels,
                    Containers = containers.ToDictionary(x => x.Id, x => new { x.Name })
                };
            else if (path == "volumes/" + volume.Name)
                result = new
                {
                    volume.Name, volume.Driver, volume.Labels, volume.Mountpoint, Scope = "local",
                    Options = (object?)null, CreatedAt = engine.ComposeCreated
                };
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
