using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>Cross-process native mutation lock and immutable Helper-owned intent/result evidence.</summary>
internal sealed partial class TailscaleControlOperations(string root, Action<string> protect, Action<string> verify, ITailscaleNativeControl native,
    TailscaleNativeLogin? login = null, TimeProvider? timeProvider = null)
{
    private static readonly JsonSerializerOptions ControlJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        MaxDepth = 16
    };
    internal static Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request) =>
        new TailscaleControlOperations(TailscaleControlProtection.Root, TailscaleControlProtection.PrepareRoot, TailscaleControlProtection.VerifyRoot, new TailscaleNativeControl()).HandleAsync(request);

    internal async Task<PrivilegedOperationResult> HandleAsync(PrivilegedOperationRequest request)
    {
        var execute = request.Operation == PrivilegedOperationKind.TailscaleControlExecute;
        var close = request.Operation == PrivilegedOperationKind.TailscaleRecoveryClose;
        var loginBegin = request.Operation == PrivilegedOperationKind.TailscaleLoginBegin;
        var loginClose = request.Operation == PrivilegedOperationKind.TailscaleLoginClose;
        var loginIdentity = request.Operation is PrivilegedOperationKind.TailscaleLoginReceipt
            or PrivilegedOperationKind.TailscaleLoginChallenge or PrivilegedOperationKind.TailscaleLoginRecoveryRead
            or PrivilegedOperationKind.TailscaleLoginClose or PrivilegedOperationKind.TailscaleLoginRecoveryReceipt;
        var clean = new PrivilegedOperationRequest(request.Operation, OperationId: request.OperationId,
            Correlation: request.Correlation, Version: request.Version, TailscaleChange: execute ? request.TailscaleChange : null,
            TailscaleRecovery: close ? request.TailscaleRecovery : null, TailscaleLogin: loginBegin ? request.TailscaleLogin : null,
            TailscaleLoginIdentity: loginIdentity ? request.TailscaleLoginIdentity : null,
            TailscaleLoginClose: loginClose ? request.TailscaleLoginClose : null);
        if (request != clean || request.Operation is not (PrivilegedOperationKind.TailscaleControlRead or PrivilegedOperationKind.TailscaleControlExecute or PrivilegedOperationKind.TailscaleControlReceipt
                or PrivilegedOperationKind.TailscaleRecoveryRead or PrivilegedOperationKind.TailscaleRecoveryClose or PrivilegedOperationKind.TailscaleRecoveryReceipt
                or PrivilegedOperationKind.TailscaleLoginBegin or PrivilegedOperationKind.TailscaleLoginObserve or PrivilegedOperationKind.TailscaleLoginReceipt or PrivilegedOperationKind.TailscaleLoginChallenge
                or PrivilegedOperationKind.TailscaleLoginRecoveryRead or PrivilegedOperationKind.TailscaleLoginClose or PrivilegedOperationKind.TailscaleLoginRecoveryReceipt)
            || request.Version != PrivilegedOperationProtocol.Version || request.OperationId is not { } id || id == Guid.Empty
            || request.Correlation?.IsValid() != true || request.Correlation.OperationId != id || execute && (request.TailscaleChange is not { } change
                || change.OperationId != id || !Valid(change))
            || close && (request.TailscaleRecovery is not { } recovery || recovery.Request is not { } closeRequest || closeRequest.OperationId != id
                || !closeRequest.Confirmed || closeRequest.ExpectedRevision is not { Length: 64 }
                || !closeRequest.ExpectedRevision.All(Uri.IsHexDigit) || !Guid.TryParseExact(recovery.Actor, "D", out var actor) || actor == Guid.Empty)
            || loginBegin && (request.TailscaleLogin is not { } login || !login.Confirmed || login.Intent.OperationId != id || !ValidLogin(login.Intent))
            || loginIdentity && (request.TailscaleLoginIdentity is not { } identity || identity.OperationId != id || !ValidLogin(identity))
            || loginClose && (request.TailscaleLoginClose is not { } loginCloseRequest || loginCloseRequest.OperationId != id
                || !loginCloseRequest.Confirmed || loginCloseRequest.ExpectedRevision is not { Length: 64 }
                || !loginCloseRequest.ExpectedRevision.All(Uri.IsHexDigit))) return Fail(PrivilegedProblemCode.InvalidRequest);
        try
        {
            if (request.Operation is PrivilegedOperationKind.TailscaleControlRead or PrivilegedOperationKind.TailscaleLoginObserve)
            {
                using var readLifetime = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                return await ObserveAsync(request.Operation, readLifetime.Token);
            }
            protect(root);
            if (request.Operation is PrivilegedOperationKind.TailscaleLoginBegin or PrivilegedOperationKind.TailscaleLoginReceipt
                or PrivilegedOperationKind.TailscaleLoginChallenge or PrivilegedOperationKind.TailscaleLoginRecoveryRead
                or PrivilegedOperationKind.TailscaleLoginClose or PrivilegedOperationKind.TailscaleLoginRecoveryReceipt)
            {
                // Login verbs take the same native lock inside their own methods; never nest it here.
                using var loginLifetime = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                return await HandleLoginAsync(request, loginLifetime.Token);
            }
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var gate = await AcquireAsync(lifetime.Token);
            protect(root);
            var intent = Read<TailscalePrepareRequest>(id, "intent");
            switch (request.Operation)
            {
                case PrivilegedOperationKind.TailscaleRecoveryReceipt:
                    return new PrivilegedOperationResult(true, TailscaleClosure: Read<TailscaleRecoveryClosure>(id, "closed", intent));
                case PrivilegedOperationKind.TailscaleRecoveryRead or PrivilegedOperationKind.TailscaleRecoveryClose:
                    return await RecoverAsync(request, intent, lifetime.Token);
                case PrivilegedOperationKind.TailscaleControlReceipt:
                    return new PrivilegedOperationResult(true, TailscaleResult: intent is null ? null : Read<TailscaleControlResult>(id, "result", intent)
                                                                                                        ?? new TailscaleControlResult(id, false, ProblemCode: "tailscale.operation.interrupted"));
            }

            var target = request.TailscaleChange!;
            if (intent is not null)
            {
                if (intent != target) return Fail(PrivilegedProblemCode.Conflict);
                return new PrivilegedOperationResult(true, TailscaleResult: Read<TailscaleControlResult>(id, "result", intent)
                                                                            ?? new TailscaleControlResult(id, false, ProblemCode: "tailscale.operation.interrupted"));
            }
            // An interrupted old helper may have left a native command in flight. No new mutation may pass it.
            if (HasUnresolved()) return Fail(PrivilegedProblemCode.Conflict);
            var baseline = await native.ReadAsync(lifetime.Token);
            if (!baseline.CanControl || baseline.Revision != target.ExpectedRevision
                || target.Action == TailscaleAction.Connect && !baseline.Authenticated
                || target.Action == TailscaleAction.ConfigurePreferences && baseline.Preferences is null
                || target.Action == TailscaleAction.Logout && !baseline.Authenticated)
                return Fail(PrivilegedProblemCode.Conflict);
            Write(id, "intent", target);
            TailscaleControlResult result;
            try
            {
                var completed = await native.ApplyAsync(target, lifetime.Token);
                var observed = await native.ReadAsync(lifetime.Token);
                var matches = target.Action switch
                {
                    TailscaleAction.Connect => observed.Connected && observed.Authenticated && observed.Preferences == baseline.Preferences,
                    TailscaleAction.Disconnect => !observed.Connected && observed.Preferences == baseline.Preferences,
                    TailscaleAction.ConfigurePreferences => observed.Preferences == target.Preferences
                        && observed.Connected == baseline.Connected && observed.Authenticated,
                    TailscaleAction.Logout => !observed.Authenticated && !observed.Connected,
                    _ => false
                };
                result = completed && matches ? new TailscaleControlResult(id, true, observed) : new TailscaleControlResult(id, false, ProblemCode: "tailscale.operation.outcome_unknown");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or OperationCanceledException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { result = new TailscaleControlResult(id, false, ProblemCode: "tailscale.operation.outcome_unknown"); }
            Write(id, "result", result);
            return new PrivilegedOperationResult(true, TailscaleResult: result);
        }
        catch (UnauthorizedAccessException) { return Fail(PrivilegedProblemCode.AccessDenied); }
        catch (PlatformNotSupportedException) { return Fail(PrivilegedProblemCode.UnsupportedOperation); }
        catch (OperationCanceledException) { return Fail(PrivilegedProblemCode.TimedOut); }
        catch (InvalidDataException) { return Fail(PrivilegedProblemCode.Conflict); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return Fail(PrivilegedProblemCode.InternalError); }
    }

    // A first observation must not bootstrap the mutation ledger. Every writer creates and
    // retains native.lock before dispatch. If that first creation crosses our read, discard it.
    private async Task<PrivilegedOperationResult> ObserveAsync(PrivilegedOperationKind kind, CancellationToken ct)
    {
        var lockPath = Path.Combine(root, "native.lock");
        var hasRoot = Exists(root, directory: true);
        if (hasRoot) verify(root);
        var locked = hasRoot && Exists(lockPath, directory: false);
        using var gate = locked ? await AcquireAsync(ct, FileMode.Open) : null;
        if (locked) verify(root);

        TailscaleControlSnapshot? control = null;
        TailscaleLoginObservation? loginState = null;
        if (kind == PrivilegedOperationKind.TailscaleControlRead)
            control = await native.ReadAsync(ct);
        else
            loginState = Observation(await Login.ReadAsync(ct));
        ct.ThrowIfCancellationRequested();

        if (hasRoot != Exists(root, directory: true)) return Fail(PrivilegedProblemCode.Conflict);
        if (hasRoot) verify(root);
        var blocked = hasRoot ? HasUnresolved() : PackagePending();
        if (locked != Exists(lockPath, directory: false)) return Fail(PrivilegedProblemCode.Conflict);
        if (control != null)
            return new(true, TailscaleControl: blocked
                ? control with { CanControl = false, ProblemCode = "tailscale.recovery_required" } : control);
        return new(true, TailscaleLoginObservation: blocked ? loginState! with { CanStart = false } : loginState);
    }

    private static bool Exists(string path, bool directory)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != directory)
                throw new UnauthorizedAccessException();
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private async Task<PrivilegedOperationResult> HandleLoginAsync(PrivilegedOperationRequest request, CancellationToken ct)
    {
        var id = request.OperationId!.Value;
        switch (request.Operation)
        {
            case PrivilegedOperationKind.TailscaleLoginBegin:
            {
                var command = request.TailscaleLogin!;
                return new PrivilegedOperationResult(true, TailscaleLoginReceipt: await BeginLoginAsync(command.Intent, command.Confirmed, ct));
            }
            case PrivilegedOperationKind.TailscaleLoginReceipt:
                return new PrivilegedOperationResult(true, TailscaleLoginReceipt: await ReadLoginReceiptAsync(request.TailscaleLoginIdentity!, ct));
            case PrivilegedOperationKind.TailscaleLoginChallenge:
            {
                using var challenge = await ReadLoginChallengeAsync(request.TailscaleLoginIdentity!, ct);
                var url = challenge.TakeAuthenticationUrl() ?? throw LoginConflict();
                var observation = challenge.Observation is { } baseline ? Observation(baseline) : throw LoginConflict();
                return new PrivilegedOperationResult(true, TailscaleLoginChallenge: new TailscaleLoginChallenge(id, url, observation));
            }
            case PrivilegedOperationKind.TailscaleLoginRecoveryRead:
            {
                var observation = await ReadLoginRecoveryAsync(request.TailscaleLoginIdentity!, ct);
                return new PrivilegedOperationResult(true, TailscaleLoginRecovery: new TailscaleLoginRecoverySnapshot(id, observation, true));
            }
            case PrivilegedOperationKind.TailscaleLoginClose:
            {
                var command = request.TailscaleLoginClose!;
                var closure = await CloseLoginAsync(request.TailscaleLoginIdentity!, command.ExpectedRevision, command.Confirmed, ct);
                return new PrivilegedOperationResult(true, TailscaleLoginClosure: closure);
            }
            case PrivilegedOperationKind.TailscaleLoginRecoveryReceipt:
                return new PrivilegedOperationResult(true, TailscaleLoginClosure: await ReadLoginClosureAsync(request.TailscaleLoginIdentity!, ct));
            default: throw LoginConflict();
        }
    }

    private async Task<PrivilegedOperationResult> RecoverAsync(PrivilegedOperationRequest request, TailscalePrepareRequest? intent, CancellationToken ct)
    {
        var id = request.OperationId!.Value;
        if (intent is null || Read<TailscaleControlResult>(id, "result", intent)?.Completed == true) return Fail(PrivilegedProblemCode.Conflict);
        var closure = Read<TailscaleRecoveryClosure>(id, "closed", intent);
        if (closure is not null)
        {
            if (request.TailscaleRecovery is { } repeated && (repeated.Actor != closure.Actor || repeated.Request.ExpectedRevision != closure.Observation.Revision))
                return Fail(PrivilegedProblemCode.Conflict);
            return new PrivilegedOperationResult(true, TailscaleRecovery: new TailscaleRecoverySnapshot(id, closure.Observation, false, closure), TailscaleClosure: closure);
        }
        // Never close while an orphaned CLI may still be writing. Reads themselves are bounded and finish before rechecking.
        if (!await native.IsQuiescentAsync(ct)) return RecoveryBlocked(id, "tailscale.recovery.cli_active");
        var before = await native.ReadAsync(ct);
        var after = await native.ReadAsync(ct);
        // A logout intent is closed from either a signed-in or signed-out observation; both are
        // real states, and the operator explicitly accepts whichever one is observed.
        var logout = intent.Action == TailscaleAction.Logout;
        if (before != after || (!logout && !after.CanControl) || after.Revision is not { Length: 64 } || !after.Revision.All(Uri.IsHexDigit) || !await native.IsQuiescentAsync(ct))
            return RecoveryBlocked(id, "tailscale.recovery.observation_changed");
        if (request.Operation == PrivilegedOperationKind.TailscaleRecoveryRead)
            return new PrivilegedOperationResult(true, TailscaleRecovery: new TailscaleRecoverySnapshot(id, after, true));
        var command = request.TailscaleRecovery!;
        if (command.Request.ExpectedRevision != after.Revision) return Fail(PrivilegedProblemCode.Conflict);
        closure = new TailscaleRecoveryClosure(id, after, DateTimeOffset.UtcNow, command.Actor);
        // A separate immutable acknowledgement. Intent/result evidence is never overwritten or manufactured.
        Write(id, "closed", closure);
        return new PrivilegedOperationResult(true, TailscaleClosure: closure);
    }
    private static PrivilegedOperationResult RecoveryBlocked(Guid id, string problem) =>
        new(true, TailscaleRecovery: new TailscaleRecoverySnapshot(id, null, false, ProblemCode: problem));

    private static bool PackagePending() => OperatingSystem.IsLinux() &&
        TailscalePackageInterlock.HasPending(TailscalePackageInterlock.PackageRoot, TailscaleControlProtection.Require);

    private bool HasUnresolved()
    {
        if (PackagePending()) return true;
        if (File.Exists(Path.Combine(root, "installation", "pending.json"))) return true;
        if (HasUnresolvedLogin()) return true;
        foreach (var pending in Directory.EnumerateFiles(root, "*.intent.json"))
        {
            var id = Guid.ParseExact(Path.GetFileName(pending)[..32], "N");
            var intent = Read<TailscalePrepareRequest>(id, "intent");
            if (intent is null || Read<TailscaleControlResult>(id, "result", intent)?.Completed != true
                && Read<TailscaleRecoveryClosure>(id, "closed", intent) is null) return true;
        }
        return false;
    }

    internal static bool HasPendingOperations() => new TailscaleControlOperations(TailscaleControlProtection.Root,
        TailscaleControlProtection.PrepareRoot, TailscaleControlProtection.VerifyRoot, new TailscaleNativeControl()).HasUnresolved();

    internal static async Task<FileStream> AcquireLifecycleAsync()
    {
        TailscaleControlProtection.PrepareRoot(TailscaleControlProtection.Root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var owner = new TailscaleControlOperations(TailscaleControlProtection.Root, TailscaleControlProtection.PrepareRoot, TailscaleControlProtection.VerifyRoot, new TailscaleNativeControl());
        var gate = await owner.AcquireAsync(timeout.Token);
        try { TailscaleControlProtection.Require(Path.Combine(TailscaleControlProtection.Root, "native.lock")); return gate; }
        catch { gate.Dispose(); throw; }
    }

    private static bool Valid(TailscalePrepareRequest change) => Enum.IsDefined(change.Action)
        && change.ExpectedRevision is { Length: 64 } && change.ExpectedRevision.All(Uri.IsHexDigit)
        && change.HasValidExitNodeBinding()
        && (change.Action == TailscaleAction.ConfigurePreferences) == (change.Preferences is not null)
        && (change.Preferences is not { } preferences || Valid(preferences));
    private static bool Valid(TailscalePreferences preferences) => preferences.ExitNode is null or "" or "auto:any"
        || System.Net.IPAddress.TryParse(preferences.ExitNode, out _);
    private static PrivilegedOperationResult Fail(PrivilegedProblemCode code) => new(false, 1, ProblemCode: code);
    private async Task<FileStream> AcquireAsync(CancellationToken ct, FileMode mode = FileMode.OpenOrCreate)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(root, "native.lock"), mode, FileAccess.ReadWrite, FileShare.None); }
            catch (FileNotFoundException) when (mode == FileMode.Open) { throw new InvalidDataException("tailscale.lock_changed"); }
            catch (DirectoryNotFoundException) when (mode == FileMode.Open) { throw new InvalidDataException("tailscale.lock_changed"); }
            catch (IOException) { await Task.Delay(50, ct); }
        }
    }
    private string PathFor(Guid id, string suffix) => Path.Combine(root, id.ToString("N") + "." + suffix + ".json");
    private static bool ValidObservation(TailscalePrepareRequest? intent, TailscaleControlSnapshot? snapshot, bool closure)
    {
        if (intent is null || snapshot is not { Preferences: not null, Revision.Length: 64 }
            || !snapshot.Revision.All(Uri.IsHexDigit) || snapshot.ProblemCode is not null) return false;
        if (!snapshot.Authenticated)
            return intent.Action == TailscaleAction.Logout && !snapshot.CanControl && !snapshot.Connected;
        if (!snapshot.CanControl) return false;
        if (closure) return true;
        return intent.Action switch
        {
            TailscaleAction.Connect => snapshot.Connected,
            TailscaleAction.Disconnect => !snapshot.Connected,
            TailscaleAction.ConfigurePreferences => snapshot.Preferences == intent.Preferences,
            _ => false
        };
    }

    private T? Read<T>(Guid id, string suffix, TailscalePrepareRequest? original = null) where T : class
    {
        var path = PathFor(id, suffix);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 65536) throw new IOException("tailscale.receipt_invalid");
        var bytes = File.ReadAllBytes(path);
        using var document = JsonDocument.Parse(bytes,new JsonDocumentOptions { MaxDepth = 16 });
        TailscaleNativeControl.Canonical(document.RootElement);
        var value = JsonSerializer.Deserialize<T>(bytes,ControlJson) ?? throw new IOException("tailscale.receipt_invalid");
        if (value is TailscalePrepareRequest intent && (intent.OperationId != id || !Valid(intent))
            || value is TailscaleControlResult result && (result.OperationId != id
                || result.Completed && (!ValidObservation(original, result.Snapshot, closure: false) || result.ProblemCode is not null)
                || !result.Completed && result.Snapshot is not null)
            || value is TailscaleRecoveryClosure closure && (closure.OperationId != id || !Guid.TryParseExact(closure.Actor, "D", out var closureActor) || closureActor == Guid.Empty
                || closure.ClosedAt == default || !ValidObservation(original, closure.Observation, closure: true))) throw new IOException("tailscale.receipt_identity");
        return value;
    }
    private void Write<T>(Guid id, string suffix, T value)
    {
        var path = PathFor(id, suffix);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options)) { JsonSerializer.Serialize(stream, value); stream.Flush(true); }
            File.Move(temp, path, overwrite: false);
            if (OperatingSystem.IsLinux()) TailscaleControlProtection.FlushDirectory(root);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
