using System.Reflection;
using RelaxKonOS.Client.Services.ServerCenter;
using Renci.SshNet;

internal static class SshExplorerBindingChecks
{
    public class Transfer : DispatchProxy
    {
        public Func<string, object?[], object?> Call = (_, _) => throw new Exception("Unexpected SFTP operation.");
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == "Dispose" ? null : Call(method.Name, args!);
    }

    private sealed class Monitor : IProgress<long>
    {
        public List<long> Events { get; } = [];
        public void Report(long value) => Events.Add(value);
    }

    public static async Task RunAsync()
    {
        var session = new SshDesktopSession(null!, null!);
        var endpoint = ServerCenterSshEndpoint.Create("fixture.invalid", 22, "test");
        var host = typeof(SshDesktopSession).GetProperty(nameof(session.Endpoint))!;
        var key = typeof(SshDesktopSession).GetProperty(nameof(session.HostKeyFingerprint))!;
        host.SetValue(session, endpoint);
        key.SetValue(session, "original");
        var source = session.CaptureFileSource();
        var transfers = DispatchProxy.Create<ISftpClient, Transfer>();
        var stub = (Transfer)transfers;
        var opens = 0;
        var files = new SshExplorerClient(session, captured =>
        {
            if (captured != source) throw new Exception("Transfer was retargeted.");
            opens++;
            return transfers;
        }).Bind(source, CancellationToken.None);

        static async Task Cancelled(Task operation)
        {
            try { await operation; }
            catch (OperationCanceledException) { return; }
            throw new Exception("Stale SSH result reached its caller.");
        }

        stub.Call = (name, _) =>
        {
            if (name != "Exists") throw new Exception("A changed fingerprint allowed a second request.");
            key.SetValue(session, "replacement");
            return false;
        };
        await Cancelled(files.MoveAsync("/a", "/b"));
        await Cancelled(files.WriteFileAsync("/a", [1]));
        if (opens != 1) throw new Exception("An invalidated binding opened a new connection.");
        key.SetValue(session, "original");

        using var lifetime = new CancellationTokenSource();
        var view = files.Bind(source, lifetime.Token);
        stub.Call = (name, args) =>
        {
            if (name == "Exists") return true;
            if (name != "DownloadFile") throw new Exception(name);
            ((Stream)args[1]!).WriteByte(42);
            lifetime.Cancel();
            return null;
        };
        await Cancelled(view.ReadFileAsync("/a"));
        await Cancelled(view.CreateDirectoryAsync("/new"));

        var progress = new Monitor();
        stub.Call = (name, args) =>
        {
            if (name == "Exists") return false;
            if (name != "UploadFile" || args[2] is not false) throw new Exception("Upload must forbid overwrite.");
            var report = (Action<ulong>)args[3]!;
            var stream = (Stream)args[0]!;
            if (stream.ReadByte() != 1) throw new Exception("Missing first chunk.");
            report(1);
            session.Disconnect();
            host.SetValue(session, endpoint);
            key.SetValue(session, source.Fingerprint);
            report(2);
            stream.ReadByte();
            throw new Exception("A disconnected upload consumed another chunk.");
        };
        using var content = new MemoryStream([1, 2]);
        await Cancelled(files.UploadAsync("/folder", "new.txt", content, progress));
        if (content.Position != 1) throw new Exception("Consumed another chunk after disconnection.");
        await Cancelled(files.ReadFileAsync("/a"));
        if (opens != 3 || !progress.Events.SequenceEqual([1L])) throw new Exception("Late SSH progress or reconnect escaped.");
        Console.WriteLine("PASS: SFTP editor binding, host key, lifetime, non-overwrite upload and reused endpoint generation.");
    }
}
