using System.Security.Cryptography;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// One instance per host lease. The key is dedicated to this host and journal,
// provisioned independently of Core. Neither reads nor retries issue new permits.
internal sealed class SquidListenerJournal : ProtectedHostJournal
{
    internal sealed record Image(SquidPublishIntent Intent, SquidInstance Instance, SquidSourceFile Original)
    {
        public override string ToString() => "Squid recovery image";
    }
    private sealed record Receipt(SquidPublishIntent Intent, SquidPublishResult Result);
    private const string Pending = "pending";
    internal SquidListenerJournal(string root, ReadOnlySpan<byte> key, Action verifyRoot, Action<string>? verifyFile = null)
        : base("RelaxKonOS/Squid/listener/v1/", root, key, verifyRoot, verifyFile) { }

    private static string Permit(Guid id) => $"{id:N}.permit";
    private static string Final(Guid id) => $"{id:N}.receipt";

    internal Image? PendingImage() => Read<Image>(Pending);

    // A retry can retire only this operation's image, and only if its
    // authenticated receipt records the same administrator decision.
    internal bool AlreadyReconciled(Guid id, SquidPublishResult expected)
    {
        if (Read<Receipt>(Final(id)) is not { } receipt) return false;
        if (receipt.Intent.OperationId != id || receipt.Result != expected) throw new IOException();
        if (PendingImage()?.Intent.OperationId == id) RetireFinished();
        return true;
    }

    internal SquidPublishIntent? PendingIntent(string scope) =>
        Read<Image>(Pending) is { } image && image.Intent.Scope == scope ? image.Intent : null;

    // The final authenticated receipt may already be durable when a worker stops before
    // unlinking the recovery image. Only the next writer under the host lease may retire it.
    private void RetireFinished()
    {
        if (Read<Image>(Pending) is not { } image) return;
        var intent = image.Intent;
        if (intent.OperationId == Guid.Empty || image.Instance.Identity != intent.Check.Instance ||
            Read<SquidPublishIntent>(Permit(intent.OperationId)) != null ||
            Read<Receipt>(Final(intent.OperationId)) is not { } receipt ||
            receipt.Intent != intent || !Terminal(receipt.Result)) throw new IOException("Squid recovery required");
        File.Delete(Path.Combine(root, Pending));
        Sync();
    }

    internal SquidPublishIntent Reserve(string scope, SquidListenerCheck check, string hash, DateTimeOffset expires)
    {
        check.OnDeserialized();
        if (string.IsNullOrWhiteSpace(scope) || scope.Length > 128 || hash.Length != 64 ||
            !hash.All(char.IsAsciiHexDigitUpper)) throw new IOException();
        var intent = new SquidPublishIntent(Guid.NewGuid(), scope, check, hash, expires);
        Prepare(intent);
        if (Lookup(intent) != null) throw new IOException();
        return intent;
    }

    internal void Prepare(SquidPublishIntent intent)
    {
        if (intent.OperationId == Guid.Empty) throw new IOException();
        var id = intent.OperationId;
        if (Read<Receipt>(Final(id)) != null || Read<SquidPublishIntent>(Permit(id)) != null ||
            Read<Image>(Pending)?.Intent.OperationId == id) return;
        RetireFinished();
        Create(Permit(id), intent);
    }

    internal SquidPublishResult? Lookup(SquidPublishIntent intent)
    {
        var unknown = new SquidPublishResult(SquidCommitState.Unknown, SquidPublishOutcome.Reconcile);
        try
        {
            var receipt = Read<Receipt>(Final(intent.OperationId));
            if (receipt != null) return receipt.Intent == intent && Terminal(receipt.Result) ? receipt.Result : unknown;
            return Read<Image>(Pending) == null && Read<SquidPublishIntent>(Permit(intent.OperationId)) == intent
                ? null : unknown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return unknown; }
    }

    internal SquidPublishResult Query(string scope, Guid operationId)
    {
        try
        {
            if (Read<Receipt>(Final(operationId)) is { } receipt &&
                receipt.Intent.OperationId == operationId && receipt.Intent.Scope == scope && Terminal(receipt.Result))
                return receipt.Result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(SquidCommitState.Unknown, SquidPublishOutcome.Reconcile);
    }

    internal Image? Recovery(SquidPublishIntent intent) =>
        Read<Image>(Pending) is { } image && image.Intent == intent ? image : null;

    internal void Begin(SquidPublishIntent intent, SquidInstance instance, SquidSourceFile original)
    {
        if (Lookup(intent) != null || instance.Identity != intent.Check.Instance ||
            string.IsNullOrEmpty(instance.BinaryStamp) || string.IsNullOrEmpty(instance.Entry) ||
            string.IsNullOrEmpty(original.Stamp)) throw new IOException();
        Create(Pending, new Image(intent, instance, original));
        File.Delete(Path.Combine(root, Permit(intent.OperationId)));
        Sync();
        if (Read<SquidPublishIntent>(Permit(intent.OperationId)) != null || Recovery(intent) is not { } image ||
            image.Instance != instance || image.Original.Identity != original.Identity || image.Original.Stamp != original.Stamp ||
            !image.Original.Bytes.AsSpan().SequenceEqual(original.Bytes)) throw new IOException();
    }

    private static bool Terminal(SquidPublishResult result) =>
        result is (SquidCommitState.Published, SquidPublishOutcome.Verified or SquidPublishOutcome.ConfigurationOnly or SquidPublishOutcome.ReconciledCandidate)
            or (SquidCommitState.NotSubmitted, SquidPublishOutcome.Conflict or SquidPublishOutcome.Denied or SquidPublishOutcome.Invalid)
            or (SquidCommitState.Restored, SquidPublishOutcome.Compensated or SquidPublishOutcome.ReconciledOriginal);

    internal SquidPublishResult Refuse(SquidPublishIntent intent, SquidPublishResult refusal)
    {
        if (refusal.Commit != SquidCommitState.NotSubmitted || !Terminal(refusal) || Lookup(intent) != null)
            throw new IOException();
        Create(Final(intent.OperationId), new Receipt(intent, refusal));
        if (Lookup(intent) != refusal) throw new IOException();
        File.Delete(Path.Combine(root, Permit(intent.OperationId)));
        Sync();
        return refusal;
    }

    internal void Finish(SquidPublishIntent intent, SquidPublishResult result)
    {
        if (!Terminal(result) || Recovery(intent) == null ||
            Read<SquidPublishIntent>(Permit(intent.OperationId)) != null) throw new IOException();
        Create(Final(intent.OperationId), new Receipt(intent, result));
        if (Lookup(intent) != result) throw new IOException();
        File.Delete(Path.Combine(root, Pending));
        Sync();
    }
}

internal sealed partial class SquidLinuxSource
{
    internal static FileStream AcquireListenerLock()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        const string path = "/etc/squid/relaxkonos.lock";
        using var parent = Open("/etc/squid", true, default);
        try { using var existing = Open(path, false, default); }
        catch (FileNotFoundException) { }
        var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
            UnixCreateMode = (UnixFileMode)0x180
        });
        try
        {
            var stamp = Inspect(file.SafeFileHandle, false);
            if ((stamp.Mode & 0xFFF) != 0x180) throw new IOException();
            Recheck(path, file.SafeFileHandle, false, stamp.Stamp, default);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal static bool ListenerPending() => ListenerMarker() != SquidMarkerState.Missing;

    internal static SquidMarkerState ListenerMarker()
    {
        try
        {
            using var directory = Open(LinuxSquidListenerHost.Root, true, default);
            if ((Inspect(directory, true).Mode & 0xFFF) != 0x1C0) return SquidMarkerState.Unknown;
            try { using var journal = OpenListenerJournal(false); }
            catch (FileNotFoundException) { return SquidMarkerState.Unknown; }
            using var pending = Open(LinuxSquidListenerHost.Root + "/pending", false, default);
            return SquidMarkerState.Present;
        }
        catch (FileNotFoundException) { return SquidMarkerState.Missing; }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return SquidMarkerState.Unknown; }
    }

    internal static async Task<bool> ReloadListenerAsync(SquidInstance instance)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        if (await InspectInstanceAsync(timeout.Token) != instance) return false;
        await CommandAsync("/usr/bin/systemctl", ["reload", "squid.service"], timeout.Token);
        return await InspectInstanceAsync(timeout.Token) == instance;
    }

    internal static SquidListenerJournal OpenListenerJournal(bool create)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        const string root = LinuxSquidListenerHost.Root;
        if (create)
        {
            using var parent = Open("/var/lib", true, default);
            Directory.CreateDirectory(root, (UnixFileMode)0x1C0);
            LinuxDirectorySync.Flush("/var/lib");
        }
        using var directory = Open(root, true, default);
        var initial = Inspect(directory, true);
        void Verify()
        {
            using var current = Open(root, true, default);
            var metadata = Inspect(current, true);
            if (metadata.Identity != initial.Identity || (metadata.Mode & 0xFFF) != 0x1C0) throw new IOException();
        }
        Verify();
        void VerifyFile(string path)
        {
            using var handle = Open(path, false, default);
            if ((Inspect(handle, false).Mode & 0xFFF) != 0x180) throw new IOException();
        }
        const string keyPath = root + "/.journal.key";
        try { VerifyFile(keyPath); }
        catch (FileNotFoundException) when (create) { }
        var key = create ? ProtectedHostJournal.LoadOrCreateKey(keyPath, verifyRoot: Verify) : ProtectedHostJournal.LoadKey(keyPath);
        try
        {
            Verify();
            VerifyFile(keyPath);
            return new(root, key, Verify, VerifyFile);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
