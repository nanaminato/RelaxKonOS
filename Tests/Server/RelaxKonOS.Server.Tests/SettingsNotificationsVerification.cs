using System.Net.Http.Json;
using System.Net.WebSockets;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Registry;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;

internal static class SettingsNotificationsVerification
{
    public static async Task RunAsync(string address, Guid owner, Guid workspaceId, Func<Task<long>> mutate)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var first = await Peer.ConnectAsync(address, owner, deadline.Token);
        await using var second = await Peer.ConnectAsync(address, owner, deadline.Token);
        await using var foreign = await Peer.ConnectAsync(address, Guid.NewGuid(), deadline.Token);
        await first.SubscribeAsync(workspaceId, allowed: true);
        await second.SubscribeAsync(workspaceId, allowed: true);
        await foreign.SubscribeAsync(workspaceId, allowed: false);
        var revision = await mutate();
        await Task.WhenAll(first.ExpectRevisionAsync(workspaceId, revision), second.ExpectRevisionAsync(workspaceId, revision));
        // A fresh connection must be invalidated even if the persisted setting has not changed again.
        await using var reconnected = await Peer.ConnectAsync(address, owner, deadline.Token);
        await reconnected.SubscribeAsync(workspaceId, allowed: true);
        await reconnected.ExpectRevisionAsync(workspaceId, revision);
        Console.WriteLine("Settings notifications passed: two connections, cross-user subscription denial, reconnect snapshot invalidation, value-free payload.");
    }

    public static async Task VerifyExplorerResetAsync(HttpClient http, string address, Guid owner, Guid workspaceId, Action<Guid> revoke)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        const string app = "relaxkonos.explorer";
        var route = AppSettingsApiRoutes.Document.Replace("{appId}", app).Replace("{scope}", "workspace").Replace("{key}", "view");
        var baseline = (await http.GetFromJsonAsync<AppSettingsDocumentDto>(route, RelaxKonOsJsonOptions.Default))!;
        using (var write = await http.PutAsJsonAsync(RegistryApiRoutes.ForUser(RegistryApiRoutes.Values, owner),
            new PutRegistryEntryRequest(RegistryScope.Workspace, WorkspaceConfigurationRegistry.ExplorerPath,
                "FileListCacheEnabled", RegistryValueType.Boolean, JsonSerializer.SerializeToElement(true), baseline.Revision),
            RelaxKonOsJsonOptions.Default))
            write.EnsureSuccessStatusCode();
        var session = Guid.NewGuid();
        await using var first = await Peer.ConnectAsync(address, owner, deadline.Token, Guid.NewGuid());
        await using var second = await Peer.ConnectAsync(address, owner, deadline.Token, Guid.NewGuid());
        await using var ending = await Peer.ConnectAsync(address, owner, deadline.Token, session);
        foreach (var peer in new[] { first, second, ending })
        {
            await peer.SubscribeAsync(workspaceId, true);
            await peer.ExpectExplorerAsync(owner, workspaceId, baseline.Revision + 1);
        }
        revoke(session);
        using (var reset = await http.DeleteAsync(AppSettingsApiRoutes.Application.Replace("{appId}", app)))
            reset.EnsureSuccessStatusCode();
        var revision = baseline.Revision + 2;
        await Task.WhenAll(first.ExpectExplorerAsync(owner, workspaceId, revision),
            second.ExpectExplorerAsync(owner, workspaceId, revision), ending.ExpectClosedWithoutExplorerAsync());
        await using var reconnected = await Peer.ConnectAsync(address, owner, deadline.Token, Guid.NewGuid());
        await reconnected.SubscribeAsync(workspaceId, true);
        await reconnected.ExpectExplorerAsync(owner, workspaceId, revision);
        using var observer = new HttpClient { BaseAddress = new Uri(address) };
        observer.DefaultRequestHeaders.Add("X-Test-Session", Guid.NewGuid().ToString());
        var restored = await observer.GetFromJsonAsync<AppSettingsDocumentDto>(route, RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(restored?.Revision == revision && !restored.Value.GetProperty("FileListCacheEnabled").GetBoolean(),
            "Observer failed to read the reset snapshot.");
        Console.WriteLine("PASS Explorer reset invalidated two observers and a reconnect without values, revoked peer disconnected before delivery, observer read defaults.");
    }

    private sealed class Peer(ClientWebSocket socket, CancellationToken cancellationToken) : IAsyncDisposable
    {
        private string _pending = "";

        public static async Task<Peer> ConnectAsync(string address, Guid userId, CancellationToken cancellationToken, Guid? session = null)
        {
            var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("X-Test-Subject", userId.ToString());
            if (session is { } id) socket.Options.SetRequestHeader("X-Test-Session", id.ToString());
            var uri = new UriBuilder(new Uri(new Uri(address), RelaxKonOsEndpoints.SettingsChangesHubPath)) { Scheme = "ws" }.Uri;
            await socket.ConnectAsync(uri, cancellationToken);
            var peer = new Peer(socket, cancellationToken);
            await peer.SendAsync(new { protocol = "json", version = 1 });
            var handshake = await peer.ReadAsync();
            if (handshake.TryGetProperty("error", out _)) throw new InvalidOperationException("Hub handshake failed.");
            return peer;
        }

        public async Task SubscribeAsync(Guid workspaceId, bool allowed)
        {
            await SendAsync(new { type = 1, invocationId = "subscribe", target = SettingsChangesMethods.Subscribe, arguments = new[] { workspaceId } });
            while (true)
            {
                var message = await ReadAsync();
                if (!message.TryGetProperty("type", out var type) || type.GetInt32() != 3) continue;
                var rejected = message.TryGetProperty("error", out _);
                if (rejected == allowed) throw new InvalidOperationException("Settings subscription authorization mismatch.");
                return;
            }
        }

        private static JsonElement? ExplorerPayload(JsonElement message)
        {
            if (!message.TryGetProperty("target", out var target) || target.GetString() != SettingsChangesMethods.RegistryChanged)
                return null;
            var payload = message.GetProperty("arguments")[0];
            return payload.GetProperty("path").GetString() == WorkspaceConfigurationRegistry.ExplorerPath ? payload : null;
        }

        public async Task ExpectExplorerAsync(Guid user, Guid workspaceId, long revision)
        {
            while (true)
            {
                if (ExplorerPayload(await ReadAsync()) is not { } payload) continue;
                TestAssert.Assert(payload.GetProperty("userId").GetGuid() == user &&
                    payload.GetProperty("scopeId").GetGuid() == workspaceId &&
                    payload.EnumerateObject().All(property => property.Name is "userId" or "scope" or "scopeId" or "path" or "revision" or "persistedRevision"),
                    "Explorer notification crossed scope or disclosed values.");
                if (payload.GetProperty("revision").GetInt64() == revision) return;
            }
        }

        public async Task ExpectClosedWithoutExplorerAsync()
        {
            try
            {
                while (true)
                {
                    var message = await ReadAsync();
                    if (message.GetProperty("type").GetInt32() == 7) return;
                    if (ExplorerPayload(message) is not null) throw new InvalidOperationException("Revoked peer received Explorer change.");
                }
            }
            catch (WebSocketException) when (!cancellationToken.IsCancellationRequested) { }
            catch (InvalidOperationException) when (socket.State == WebSocketState.CloseReceived) { }
        }

        public async Task ExpectRevisionAsync(Guid workspaceId, long revision)
        {
            while (true)
            {
                var message = await ReadAsync();
                if (!message.TryGetProperty("target", out var target) || target.GetString() != SettingsChangesMethods.Changed) continue;
                var payload = message.GetProperty("arguments")[0];
                if (payload.EnumerateObject().Any(property => property.Name is not ("workspaceId" or "revision" or "persistedRevision" or "settingId" or "scope")))
                    throw new InvalidOperationException("Settings notifications must not include preference values.");
                if (payload.GetProperty("workspaceId").GetGuid() != workspaceId)
                    throw new InvalidOperationException("Settings notification crossed Workspace boundary.");
                if (payload.GetProperty("revision").GetInt64() == revision) return;
            }
        }

        private async Task SendAsync(object message)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + '\u001e');
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken);
        }

        private async Task<JsonElement> ReadAsync()
        {
            var buffer = new byte[4096];
            while (true)
            {
                var separator = _pending.IndexOf('\u001e');
                if (separator >= 0)
                {
                    using var document = JsonDocument.Parse(_pending[..separator]);
                    _pending = _pending[(separator + 1)..];
                    return document.RootElement.Clone();
                }
                var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                if (received.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("Settings Hub closed unexpectedly.");
                _pending += Encoding.UTF8.GetString(buffer, 0, received.Count);
            }
        }

        public ValueTask DisposeAsync()
        {
            socket.Abort();
            socket.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
