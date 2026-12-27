using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RelaxKonOS.Protocol.ProxyServer;

internal sealed class ProxyFullServerTrafficProbe : IDisposable
{
    private readonly string serverName = "proxy-fixture.example";
    private readonly TcpListener origin;
    private readonly RSA? key;
    private readonly X509Certificate2? certificate;
    private readonly string fingerprint;
    private int inboundPort;
    private readonly List<TcpClient> connections = [];

    internal ProxyFullServerTrafficProbe()
    {
        origin = new(IPAddress.Parse("93.184.216.34"), 0);
        key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={serverName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(serverName);
        request.CertificateExtensions.Add(san.Build());
        certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        origin.Start();
    }

    // The Windows fixture already issued its certificate in the service account.
    internal ProxyFullServerTrafficProbe(int port, string expectedFingerprint)
    {
        var address = IPAddress.Parse("192.0.2.147");
        var owners = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(address))).ToArray();
        if (!OperatingSystem.IsWindows() || owners.Length != 1 ||
            owners[0].NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            throw new InvalidOperationException("Expected the temporary Windows loopback origin.");
        serverName = "expiry.example";
        fingerprint = expectedFingerprint;
        inboundPort = port;
        origin = new(address, 0);
        origin.Start();
    }

    internal ProxyServerMaterial CreateMaterial(ProxyServerMaterial material)
    {
        if (certificate == null || key == null) throw new InvalidOperationException("The test service owns this certificate.");
        var inbound = material.Configuration.Inbounds.Single();
        inboundPort = inbound.ListenPort;
        return material with
        {
            Configuration = material.Configuration with
            {
                Inbounds = [inbound with { Protocol = ProxyServerProtocol.VlessTls, CertificateId = Guid.NewGuid(), ServerName = serverName }]
            },
            Keys = [],
            Certificates = [new(inbound.Id, certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem(), "fixture")]
        };
    }

    internal async Task<SslStream> ForwardAsync(string credential, CancellationToken ct)
    {
        var stream = await ConnectAsync(ct);
        try
        {
            await SendAsync(stream, credential, ct);
            var accepted = await origin.AcceptTcpClientAsync(ct);
            connections.Add(accepted);
            var data = new byte[1];
            await accepted.GetStream().ReadExactlyAsync(data, ct);
            if (data[0] != 42) throw new InvalidOperationException("Authorized traffic did not reach the isolated origin.");
            await accepted.GetStream().WriteAsync(data, ct);
            var response = new byte[3];
            await stream.ReadExactlyAsync(response, ct);
            if (!response.AsSpan().SequenceEqual(new byte[] { 0, 0, 42 }))
                throw new InvalidOperationException("Authorized traffic did not return through sing-box.");
            return stream;
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    // Require a second round trip on the same stream immediately before expiry.
    // Both sockets stay open here until the runtime terminates the forwarding session.
    internal async Task VerifyEstablishedExpiryAsync(string credential, DateTimeOffset due, CancellationToken ct)
    {
        var remaining = due - DateTimeOffset.UtcNow;
        if (remaining < TimeSpan.FromSeconds(5) || remaining > TimeSpan.FromMinutes(2))
            throw new InvalidOperationException("Missing pre-expiry observation window.");

        using var stream = await ForwardAsync(credential, ct);
        var peer = connections[^1].GetStream();
        var wait = due.AddSeconds(-2) - DateTimeOffset.UtcNow;
        if (wait <= TimeSpan.Zero) throw new InvalidOperationException("Missed the pre-expiry round trip.");
        await Task.Delay(wait, ct);
        var challenge = RandomNumberGenerator.GetBytes(16);
        var received = new byte[challenge.Length];
        await stream.WriteAsync(challenge, ct);
        await peer.ReadExactlyAsync(received, ct);
        await peer.WriteAsync(received, ct);
        await stream.ReadExactlyAsync(received, ct);
        if (!challenge.AsSpan().SequenceEqual(received) || DateTimeOffset.UtcNow >= due)
            throw new InvalidOperationException("Missing live traffic before expiry.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        async Task ObserveCloseAsync(Stream connection)
        {
            await ClosedAsync(connection, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow < due)
                throw new InvalidOperationException("The connection closed before expiry.");
        }
        await Task.WhenAll(ObserveCloseAsync(stream), ObserveCloseAsync(peer));
    }

    internal async Task DeniedAsync(string credential, CancellationToken ct)
    {
        using var stream = await ConnectAsync(ct);
        await SendAsync(stream, credential, ct);
        await ClosedAsync(stream, ct);
        if (origin.Pending()) throw new InvalidOperationException("An expired credential reached the isolated origin.");
    }

    internal static async Task ClosedAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            if (await stream.ReadAsync(new byte[1], ct) != 0)
                throw new InvalidOperationException("A revoked connection forwarded another byte.");
        }
        catch (IOException) when (!ct.IsCancellationRequested) { }
    }

    private async Task<SslStream> ConnectAsync(CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try { await socket.ConnectAsync(IPAddress.Loopback, inboundPort, ct); }
        catch { socket.Dispose(); throw; }
        var tls = new SslStream(new NetworkStream(socket, ownsSocket: true), false, (_, peer, _, errors) =>
            peer?.GetCertHashString(HashAlgorithmName.SHA256) == fingerprint
            && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0);
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = serverName }, ct);
            return tls;
        }
        catch { await tls.DisposeAsync(); throw; }
    }

    private async Task SendAsync(Stream stream, string credential, CancellationToken ct)
    {
        var endpoint = (IPEndPoint)origin.LocalEndpoint;
        var port = endpoint.Port;
        byte[] packet = [0, .. Guid.Parse(credential).ToByteArray(bigEndian: true), 0, 1,
            (byte)(port >> 8), (byte)port, 1, .. endpoint.Address.GetAddressBytes(), 42];
        await stream.WriteAsync(packet, ct);
    }

    public void Dispose()
    {
        foreach (var connection in connections) connection.Dispose();
        origin.Stop();
        certificate?.Dispose();
        key?.Dispose();
    }
}
