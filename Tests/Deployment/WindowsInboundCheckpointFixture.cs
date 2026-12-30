using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// One isolated custodian per test. No certificate store changes.
public sealed class WindowsInboundCheckpointFixture : IDisposable
{
    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly X509Certificate2 server;
    private readonly HashSet<string> challenges = new HashSet<string>();
    private readonly Task loop;
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private volatile string reference;
    public string Authority { get; }
    public string Pin { get; }
    public string Url { get; }
    public int Count { get { lock (challenges) return challenges.Count; } }

    public WindowsInboundCheckpointFixture(Guid instance, string earlier)
    {
        var now = DateTimeOffset.UtcNow;
        using var caKey = RSA.Create(2048);
        var ca = new CertificateRequest("CN=Isolated recovery test", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        ca.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        ca.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var root = ca.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        Authority = Convert.ToBase64String(root.RawData);
        using var key = RSA.Create(2048);
        var leaf = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        leaf.CertificateExtensions.Add(san.Build());
        leaf.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        leaf.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
        using var issued = leaf.Create(root, now.AddMinutes(-1), now.AddMinutes(30), RandomNumberGenerator.GetBytes(16));
        // Schannel requires a key container. Import into a temporary user
        // container owned by this certificate and released on Dispose.
        using var ephemeral = issued.CopyWithPrivateKey(key);
        var pfx = ephemeral.Export(X509ContentType.Pkcs12);
        try { server = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
        Pin = server.GetCertHashString(HashAlgorithmName.SHA256);
        Publish(earlier);
        listener.Start();
        Url = "https://" + listener.LocalEndpoint + "/v1/inbound/" + instance.ToString("D") + "/latest";
        loop = ServeAsync();
    }

    public void Publish(string value)
    {
        if (!Regex.IsMatch(value, @"\ARK-INBOUND-1-[A-F0-9]{64}\z")) throw new InvalidDataException();
        reference = value;
    }

    private async Task ServeAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(stop.Token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var stream = new SslStream(client.GetStream());
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = server }, timeout.Token);
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            var first = await reader.ReadLineAsync(timeout.Token);
            if (first != "GET " + new Uri(Url).AbsolutePath + " HTTP/1.1") throw new InvalidDataException();
            string nonce = null;
            bool noStore = false;
            for (int i = 0; ; i++)
            {
                string line = await reader.ReadLineAsync(timeout.Token);
                if (line == null || i > 32) throw new InvalidDataException();
                if (line == "") break;
                const string challenge = "X-RelaxKonOS-Challenge: ";
                if (line.StartsWith(challenge, StringComparison.OrdinalIgnoreCase))
                {
                    if (nonce != null) throw new InvalidDataException();
                    nonce = line.Substring(challenge.Length);
                }
                if (line.StartsWith("Cache-Control: ", StringComparison.OrdinalIgnoreCase))
                    noStore = line.Contains("no-store");
                if (Regex.IsMatch(line, "^(Authorization|Cookie|Content-Length|Transfer-Encoding):", RegexOptions.IgnoreCase))
                    throw new InvalidDataException();
            }
            lock (challenges)
            {
                if (!noStore || nonce == null || !Regex.IsMatch(nonce, @"\A[A-F0-9]{64}\z") || !challenges.Add(nonce))
                    throw new InvalidDataException();
            }
            var reply = "HTTP/1.1 200 OK\r\nCache-Control: no-store\r\nContent-Type: application/octet-stream\r\n" +
                "Content-Length: 78\r\nConnection: close\r\nX-RelaxKonOS-Challenge: " + nonce + "\r\n\r\n" + reference + "\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), timeout.Token);
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        try { loop.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { server.Dispose(); stop.Dispose(); }
    }
}
