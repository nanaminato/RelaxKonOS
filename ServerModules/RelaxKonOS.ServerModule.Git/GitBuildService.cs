using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.ServerModule.Abstractions;
using RelaxKonOS.ServerModule.Git.Contracts;
using static RelaxKonOS.ServerModule.Git.Contracts.GitBuildLedger;

namespace RelaxKonOS.ServerModule.Git;

/// <summary>Protected credentials and a durable, bounded build ledger. An unfinished build becomes
/// interrupted when its runtime opens the ledger; a retry with the same key never reruns it.</summary>
public sealed partial class GitBuildService : IGitBuildService, IDisposable
{
    private static readonly Regex Sha = new("\\A[a-fA-F0-9]{40}\\z", RegexOptions.Compiled);
    private static readonly Regex Ref = new("\\A(refs/(heads|tags)/)?[A-Za-z0-9][A-Za-z0-9._/-]{0,199}\\z", RegexOptions.Compiled);
    private static readonly Regex Builder = new("\\A[a-z][a-z0-9-]{0,39}\\z", RegexOptions.Compiled);
    private readonly object _gate = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _active = new();
    private readonly string _path;
    private readonly IDataProtector _protector;
    private readonly GitBuildOptions _options;
    private Ledger _ledger = new([], []);
    private bool _unavailable;
    private bool _recoveryRequired;
    private readonly IModuleWorkLeaseSource _workLeases;
    private readonly IGitBuildCommandRunner _commands;
    private readonly ILogger<GitBuildService> _logger;

    public GitBuildService(string contentRootPath, IDataProtectionProvider protection, GitBuildOptions options,
        IModuleWorkLeaseSource workLeases, IGitBuildCommandRunner commands, ILogger<GitBuildService> logger)
    {
        this._options = options;
        this._workLeases = workLeases; this._commands = commands; this._logger = logger;
        _path = Path.Combine(contentRootPath, options.RootDirectory, "builds.json");
        _protector = protection.CreateProtector("RelaxKonOS.GitBuild.Credentials.v1");
        try
        {
            _ledger = ReadLedger(_path, out _revision);
            var interrupted = _ledger.Builds.Select(entry => entry.Operation.State is "queued" or "running"
                ? entry with { Operation = entry.Operation with
                    { State = "interrupted", ProblemCode = "git-build.interrupted", FinishedAt = DateTimeOffset.UtcNow } }
                : entry).ToArray();
            if (!interrupted.SequenceEqual(_ledger.Builds)) Save(_ledger with { Builds = interrupted });
            _recoveryRequired = interrupted.Any(NeedsRecovery);
        }
        catch { _unavailable = true; }
    }

    public GitBuildCredentialDto[] Credentials(Guid owner)
    {
        lock (_gate) { Ensure(); return [.. _ledger.Credentials.Where(x => x.Owner == owner).Select(x => new GitBuildCredentialDto(x.Id, x.Name))]; }
    }

    private static void RequireAccess(Func<bool> current)
    {
        if (!current()) throw new GitBuildProblem("git-build.access-revoked", 403);
    }

    public GitBuildCredentialDto SetCredential(Guid owner, GitBuildCredentialRequest request, Func<bool> current)
    {
        if (request.Name is not { Length: >= 1 and <= 80 } || string.IsNullOrWhiteSpace(request.Name)
            || request.Token is not { Length: >= 1 and <= 4096 }
            || request.Name.Any(char.IsControl) || request.Token.Any(char.IsControl))
            throw new GitBuildProblem("git-build.invalid-credential", 400);
        lock (_gate)
        {
            Ensure();
            RequireAccess(current);
            if (_ledger.Credentials.Any(x => x.Owner == owner && x.Name == request.Name.Trim()))
                throw new GitBuildProblem("git-build.credential-name-conflict");
            var entry = new Credential(Guid.NewGuid(), owner, request.Name.Trim(), _protector.Protect(request.Token));
            SaveAuthorized(_ledger with { Credentials = [.. _ledger.Credentials, entry] }, current);
            return new GitBuildCredentialDto(entry.Id, entry.Name);
        }
    }

    public async Task<GitBuildResolvedDto> ResolveAsync(Guid owner, GitBuildResolveRequest request, Func<bool> current, CancellationToken ct)
    {
        var url = ValidUrl(request.RepositoryUrl);
        var reference = ValidRef(request.Reference);
        if (request.CredentialId is not null && new Uri(url).Host != "github.com")
            throw new GitBuildProblem("git-build.private-host-unsupported", 400);
        RequireAccess(current);
        using var credential = ReserveCredential(owner, request.CredentialId);
        RequireAccess(current);
        var env = GitEnvironment(credential?.Value);
        var result = await RunAsync("git", ["ls-remote", "--exit-code", url, reference], env, TimeSpan.FromSeconds(30), ct);
        if (result.ExitCode != 0) throw new GitBuildProblem("git-build.ref-unavailable");
        var matches = result.Lines.Select(line => line.Split('\t', 2))
            .Where(parts => parts.Length == 2 && Sha.IsMatch(parts[0]) && parts[1] == reference).ToArray();
        if (matches.Length != 1) throw new GitBuildProblem("git-build.ref-unavailable");
        // Annotated tags point at tag objects. Resolve the peeled commit instead of accepting an
        // ambiguous tag object as a build input.
        if (reference.StartsWith("refs/tags/", StringComparison.Ordinal))
        {
            RequireAccess(current);
            var peeled = await RunAsync("git", ["ls-remote", "--exit-code", url, reference + "^{}"], env, TimeSpan.FromSeconds(30), ct);
            var line = peeled.Lines.FirstOrDefault();
            if (peeled.ExitCode == 0 && line is not null && line.Length >= 40 && Sha.IsMatch(line[..40]))
                return new GitBuildResolvedDto(url, reference, line[..40].ToLowerInvariant());
        }
        return new GitBuildResolvedDto(url, reference, matches[0][0].ToLowerInvariant());
    }

    public async Task<GitBuildRefDto[]> RefsAsync(Guid owner, GitBuildResolveRequest request, Func<bool> current, CancellationToken ct)
    {
        var url = ValidUrl(request.RepositoryUrl);
        if (request.CredentialId is not null && new Uri(url).Host != "github.com")
            throw new GitBuildProblem("git-build.private-host-unsupported", 400);
        RequireAccess(current);
        using var credential = ReserveCredential(owner, request.CredentialId);
        RequireAccess(current);
        var result = await RunAsync("git", ["ls-remote", url, "refs/heads/*", "refs/tags/*"],
            GitEnvironment(credential?.Value), TimeSpan.FromSeconds(30), ct);
        if (result.ExitCode != 0) throw new GitBuildProblem("git-build.ref-unavailable");
        return [.. result.Lines.Select(line => line.Split('\t', 2))
            .Where(parts => parts.Length == 2 && Sha.IsMatch(parts[0])
                && (parts[1].StartsWith("refs/heads/", StringComparison.Ordinal)
                    || parts[1].StartsWith("refs/tags/", StringComparison.Ordinal))
                && !parts[1].EndsWith("^{}", StringComparison.Ordinal))
            .Take(200).Select(parts => new GitBuildRefDto(parts[1], parts[0].ToLowerInvariant()))];
    }

    public GitBuildOperationDto[] Builds(Guid owner)
    {
        lock (_gate) { Ensure(); return [.. _ledger.Builds.Where(x => x.Owner == owner).Select(x => x.Operation)
            .OrderByDescending(x => x.CreatedAt).Take(200)]; }
    }

    public GitBuildOperationDto? Get(Guid owner, Guid id)
    {
        lock (_gate) { Ensure(); return _ledger.Builds.FirstOrDefault(x => x.Owner == owner && x.Operation.Id == id)?.Operation; }
    }

    public GitBuildOperationDto Artifact(Guid owner, Guid id)
    {
        var operation = Get(owner, id) ?? throw new GitBuildProblem("git-build.not-found", 404);
        if (operation.State != "succeeded" || operation.ImageReference is null || operation.ImageId is null)
            throw new GitBuildProblem("git-build.artifact-unavailable");
        return operation;
    }

    public async Task<GitBuildOperationDto> StartAsync(Guid owner, GitBuildRequest request, string key, Func<bool> current, CancellationToken ct)
    {
        if (key is not { Length: >= 8 and <= 128 } || key.Any(char.IsControl)) throw new GitBuildProblem("git-build.idempotency-required", 400);
        var url = ValidUrl(request.RepositoryUrl);
        var reference = ValidRef(request.Reference);
        if (request.CredentialId is not null && new Uri(url).Host != "github.com")
            throw new GitBuildProblem("git-build.private-host-unsupported", 400);
        if (string.IsNullOrWhiteSpace(request.CommitSha) || !Sha.IsMatch(request.CommitSha))
            throw new GitBuildProblem("git-build.invalid-sha", 400);
        var context = ValidPath(request.ContextDirectory, allowRoot: true);
        var dockerfile = ValidPath(request.Dockerfile, allowRoot: false);
        var canonical = request with { RepositoryUrl = url, Reference = reference, CommitSha = request.CommitSha.ToLowerInvariant(), ContextDirectory = context, Dockerfile = dockerfile };
        var requestHash = Hash(JsonSerializer.Serialize(canonical, Json));
        var keyHash = Hash(owner.ToString("D") + "\n" + key);
        lock (_gate)
        {
            Ensure();
            RequireAccess(current);
            var replay = FindReplay(keyHash);
            if (replay is not null)
            {
                if (replay.Owner != owner || replay.RequestHash != requestHash) throw new GitBuildProblem("git-build.idempotency-conflict");
                return replay.Operation;
            }
            if (_recoveryRequired) throw new GitBuildProblem("git-build.recovery-required");
        }
        CheckBuilderOptions();
        var selected = await SelectEngineAsync(ct);
        RequireAccess(current);
        using var admission = GitBuildSocket.Open(selected);
        await CheckBuilderAsync(admission, ct, () => RequireAccess(current));
        var resolved = await ResolveAsync(owner, new GitBuildResolveRequest(url, reference, canonical.CredentialId), current, ct);
        if (!string.Equals(resolved.CommitSha, canonical.CommitSha, StringComparison.Ordinal))
            throw new GitBuildProblem("git-build.ref-moved");
        GitBuildOperationDto operation;
        IModuleWorkLease? workLease = null;
        lock (_gate)
        {
            Ensure();
            RequireAccess(current);
            var previous = FindReplay(keyHash);
            if (previous is not null)
            {
                if (previous.Owner != owner || previous.RequestHash != requestHash) throw new GitBuildProblem("git-build.idempotency-conflict");
                return previous.Operation;
            }
            if (_recoveryRequired) throw new GitBuildProblem("git-build.recovery-required");
            if (_active.Count != 0) throw new GitBuildProblem("git-build.busy");
            _ = Token(owner, canonical.CredentialId);
            operation = new GitBuildOperationDto(Guid.NewGuid(), url, reference, canonical.CommitSha, context, dockerfile,
                "queued", null, null, null, DateTimeOffset.UtcNow, null, []);
            // Keep minimal old entries so a delayed retry can never allocate a second build.
            var old = _ledger.Builds.Select((entry, index) => index < _ledger.Builds.Length - 199
                ? entry with { Operation = entry.Operation with { Logs = [] } } : entry);
            workLease = _workLeases.Acquire();
            try
            {
                SaveAuthorized(_ledger with
                {
                    Builds = [.. old, new BuildEntry(owner, keyHash, requestHash, operation, DispatchStarted: false)]
                }, current);
                _active.Add(operation.Id, CancellationTokenSource.CreateLinkedTokenSource(workLease.Stopping));
            }
            catch { workLease.Dispose(); throw; }
        }
        var engine = admission.Transfer();
        _ = Task.Run(async () =>
        {
            try { await ExecuteAsync(owner, canonical, operation.Id, engine, workLease.Stopping); }
            catch (Exception error)
            {
                workLease.RequireRecovery();
                _logger.LogError("Git build {BuildId} could not persist or clean up its execution. ExceptionType={ExceptionType}", operation.Id, error.GetType().Name);
            }
            finally
            {
                // A durable recovery receipt must remain readable through the current generation.
                lock (_gate)
                {
                    if (_unavailable) workLease.RequireRecovery();
                }
                engine.Dispose();
                workLease.Dispose();
            }
        }, CancellationToken.None);
        return operation;
    }

    public GitBuildOperationDto Cancel(Guid owner, Guid id, Func<bool> current)
    {
        lock (_gate)
        {
            Ensure();
            var entry = _ledger.Builds.FirstOrDefault(x => x.Owner == owner && x.Operation.Id == id)
                ?? throw new GitBuildProblem("git-build.not-found", 404);
            RequireAccess(current);
            if (_active.TryGetValue(id, out var source)) source.Cancel();
            return entry.Operation;
        }
    }

    private async Task ExecuteAsync(Guid owner, GitBuildRequest request, Guid id, GitBuildSocket engine, CancellationToken hostStopping)
    {
        var image = $"relaxkonos-git:build-{id:N}";
        var state = "failed";
        var buildDispatched = false;
        string? problemCode = null;
        string? imageId = null;
        try
        {
            // Builder preflight itself can own a CLI process. Until it has drained, even a
            // pre-dispatch crash is uncertain and cannot be used to release the old operation.
            UpdateEntry(id, entry => entry with { Operation = entry.Operation with { State = "running" }, DispatchStarted = null });
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(Math.Clamp(_options.TimeoutMinutes, 1, 120)));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _active[id].Token);
            var ct = linked.Token;
            await CheckBuilderAsync(engine, ct, ct.ThrowIfCancellationRequested);
            UpdateEntry(id, entry => entry with { DispatchStarted = false });
            var token = Token(owner, request.CredentialId);
            var uri = request.RepositoryUrl + "?ref=" + Uri.EscapeDataString(request.CommitSha)
                + "&checksum=" + request.CommitSha;
            if (request.ContextDirectory != ".") uri += "&subdir=" + Uri.EscapeDataString(request.ContextDirectory);
            var args = new List<string> { "buildx", "build", "--builder", _options.BuilderName, "--progress", "plain",
                "--pull", "--load", "--tag", image, "--file", request.Dockerfile };
            var env = new Dictionary<string, string>();
            if (token is not null)
            {
                args.AddRange(["--secret", "id=GIT_AUTH_TOKEN.github.com,env=GIT_AUTH_TOKEN"]);
                env["GIT_AUTH_TOKEN"] = token;
            }
            args.Add(uri);
            ct.ThrowIfCancellationRequested();
            UpdateEntry(id, entry => entry with { DispatchStarted = true });
            buildDispatched = true;
            var output = await RunDockerAsync(engine, args, env, TimeSpan.FromMinutes(Math.Clamp(_options.TimeoutMinutes, 1, 120)), ct,
                batch => Append(id, batch, token));
            if (output.ExitCode != 0) throw new GitBuildProblem("git-build.build-failed");
            var inspect = await RunDockerAsync(engine, ["image", "inspect", "--format", "{{.Id}}", image], new Dictionary<string, string>(), TimeSpan.FromSeconds(20), ct);
            imageId = inspect.Lines.FirstOrDefault()?.Trim();
            if (inspect.ExitCode != 0 || imageId is null || !Regex.IsMatch(imageId, "^sha256:[a-f0-9]{64}$"))
                throw new GitBuildProblem("git-build.image-unavailable");
            state = "succeeded";
        }
        catch (OperationCanceledException)
        {
            var cancelled = _active.TryGetValue(id, out var source) && source.IsCancellationRequested;
            state = hostStopping.IsCancellationRequested ? "interrupted" : cancelled ? "cancelled" : "failed";
            problemCode = "git-build." + (state == "failed" ? "timeout" : state);
        }
        catch (GitBuildProblem error)
        {
            problemCode = error.Code;
        }
        catch (Exception)
        {
            problemCode = "git-build.execution-failed";
        }
        try
        {
            if (buildDispatched && state != "succeeded" && problemCode != "git-build.process-cleanup-failed")
            {
                try
                {
                    var removed = await RunDockerAsync(engine, ["image", "rm", image], new Dictionary<string, string>(),
                        TimeSpan.FromSeconds(15), CancellationToken.None);
                    if (removed.ExitCode != 0)
                    {
                        var remaining = await RunDockerAsync(engine, ["image", "ls", "--quiet", "--filter", $"reference={image}"],
                            new Dictionary<string, string>(), TimeSpan.FromSeconds(15), CancellationToken.None);
                        if (remaining.ExitCode != 0 || remaining.Lines.Count != 0)
                            throw new GitBuildProblem("git-build.image-cleanup-unverified");
                    }
                }
                catch (Exception error)
                {
                    lock (_gate) _recoveryRequired = true;
                    state = "interrupted";
                    problemCode = error is GitBuildProblem { Code: "git-build.process-cleanup-failed" }
                        ? "git-build.process-cleanup-failed" : "git-build.image-cleanup-unverified";
                }
            }
            UpdateEntry(id, entry => entry with
            {
                DispatchStarted = problemCode == "git-build.process-cleanup-failed" ? entry.DispatchStarted : buildDispatched,
                Operation = entry.Operation with
                {
                    State = state,
                    ProblemCode = problemCode,
                    ImageReference = state == "succeeded" ? image : null,
                    ImageId = state == "succeeded" ? imageId : null,
                    FinishedAt = DateTimeOffset.UtcNow
                }
            });
        }
        finally
        {
            lock (_gate) { if (_active.Remove(id, out var source)) source.Dispose(); }
        }
    }

    internal Func<string, string?> ReadEnvironment { get; init; } = Environment.GetEnvironmentVariable;

    private async Task<string> SelectEngineAsync(CancellationToken ct)
    {
        // A remote context must never be silently redirected to a local image store.
        if (!string.IsNullOrEmpty(ReadEnvironment("DOCKER_CONTEXT")))
            throw new GitBuildProblem("git-build.builder-unavailable", 503);
        var host = ReadEnvironment("DOCKER_HOST");
        if (string.IsNullOrEmpty(host))
        {
            var context = await RunAsync("docker", ["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"],
                new Dictionary<string, string>(), TimeSpan.FromSeconds(15), ct);
            if (context.ExitCode != 0 || context.Lines is not ["unix:///var/run/docker.sock"])
                throw new GitBuildProblem("git-build.builder-unavailable", 503);
            return context.Lines[0];
        }

        // Support an explicitly configured private socket, never a URL with authority or query options.
        if (!Regex.IsMatch(host, @"\Aunix://(?:/[a-zA-Z0-9._-]+)+\z") ||
            host.Split('/').Any(part => part is "." or ".."))
            throw new GitBuildProblem("git-build.builder-unavailable", 503);
        return host;
    }

    private async Task<(int ExitCode, List<string> Lines)> RunDockerAsync(GitBuildSocket engine, IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct,
        Action<IReadOnlyList<string>>? onOutput = null)
    {
        (int ExitCode, List<string> Lines) result;
        await using (var relay = await engine.BeginCommandAsync(ct))
        {
            result = await RunAsync("docker", ["--host", relay.Host, .. args], new Dictionary<string, string>(environment)
                { ["DOCKER_HOST"] = relay.Host }, timeout, ct, onOutput);
        }
        await engine.VerifyAsync(ct);
        return result;
    }

    private void CheckBuilderOptions()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(_options.BuilderName)
            || string.IsNullOrWhiteSpace(_options.BuilderContainer) || !Builder.IsMatch(_options.BuilderName)
            || !Builder.IsMatch(_options.BuilderContainer) || string.IsNullOrWhiteSpace(_options.BuilderNetwork)
            || !Builder.IsMatch(_options.BuilderNetwork)
            || _options.BuilderNetwork is "host" or "bridge" or "none" or "default")
            throw new GitBuildProblem("git-build.builder-unconfigured", 503);
    }

    private async Task CheckBuilderAsync(GitBuildSocket engine, CancellationToken ct, Action beforeRead)
    {
        CheckBuilderOptions();
        beforeRead();
        var details = await RunDockerAsync(engine, ["buildx", "inspect", _options.BuilderName], new Dictionary<string, string>(), TimeSpan.FromSeconds(15), ct);
        if (details.ExitCode != 0 || !HasExpectedBuilderEndpoint(details.Lines, _options.BuilderContainer))
            throw new GitBuildProblem("git-build.builder-unavailable", 503);
        // The command runner bounds each line. Project only the policy fields, reducing collections to presence flags.
        const string hostPolicy = "{\"Privileged\":{{json .HostConfig.Privileged}},\"Memory\":{{json .HostConfig.Memory}},\"PidsLimit\":{{json .HostConfig.PidsLimit}},"
            + "\"NanoCpus\":{{json .HostConfig.NanoCpus}},\"CpuQuota\":{{json .HostConfig.CpuQuota}},\"CpuPeriod\":{{json .HostConfig.CpuPeriod}},"
            + "\"NetworkMode\":{{json .HostConfig.NetworkMode}},\"Binds\":{{if index .HostConfig \"Binds\"}}true{{else}}false{{end}},\"Mounts\":{{if index .HostConfig \"Mounts\"}}true{{else}}false{{end}},"
            + "\"VolumesFrom\":{{if index .HostConfig \"VolumesFrom\"}}true{{else}}false{{end}},\"CapAdd\":{{if index .HostConfig \"CapAdd\"}}true{{else}}false{{end}},\"PidMode\":{{json (index .HostConfig \"PidMode\")}}}";
        beforeRead();
        var inspect = await RunDockerAsync(engine, ["inspect", "--format", hostPolicy, _options.BuilderContainer], new Dictionary<string, string>(), TimeSpan.FromSeconds(15), ct);
        if (inspect.ExitCode != 0 || inspect.Lines.Count != 1) throw new GitBuildProblem("git-build.builder-unavailable", 503);
        beforeRead();
        var identity = await RunDockerAsync(engine, ["inspect", "--format", "{{.Config.User}}", _options.BuilderContainer], new Dictionary<string, string>(), TimeSpan.FromSeconds(15), ct);
        var user = identity.Lines.FirstOrDefault()?.Trim();
        if (identity.ExitCode != 0 || string.IsNullOrWhiteSpace(user) || user.Split(':', 2)[0] is "0" or "root")
            throw new GitBuildProblem("git-build.builder-unrestricted", 503);
        beforeRead();
        var running = await RunDockerAsync(engine, ["inspect", "--format", "{{.State.Running}}", _options.BuilderContainer], new Dictionary<string, string>(), TimeSpan.FromSeconds(15), ct);
        if (running.ExitCode != 0 || running.Lines.FirstOrDefault()?.Trim() != "true")
            throw new GitBuildProblem("git-build.builder-unavailable", 503);
        try
        {
            using var document = JsonDocument.Parse(inspect.Lines[0]);
            var host = document.RootElement;
            long Number(string name) => host.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;
            var memory = Number("Memory");
            var pids = Number("PidsLimit");
            var nanoCpus = Number("NanoCpus");
            var quota = Number("CpuQuota");
            var period = Number("CpuPeriod");
            var cpu = nanoCpus > 0 ? nanoCpus / 1_000_000_000d : period > 0 && quota > 0 ? (double)quota / period : 0;
            if (host.GetProperty("Privileged").GetBoolean() || memory <= 0 || memory > _options.MaximumMemoryBytes
                || pids <= 0 || pids > _options.MaximumPids || cpu <= 0 || cpu > _options.MaximumCpuCores
                || host.GetProperty("NetworkMode").GetString() != _options.BuilderNetwork
                || host.GetProperty("Binds").GetBoolean() || host.GetProperty("Mounts").GetBoolean()
                || host.GetProperty("VolumesFrom").GetBoolean() || host.GetProperty("CapAdd").GetBoolean()
                || host.TryGetProperty("PidMode", out var pidMode) && pidMode.GetString() == "host")
                throw new GitBuildProblem("git-build.builder-unrestricted", 503);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new GitBuildProblem("git-build.builder-unavailable", 503);
        }
    }

    private static bool HasExpectedBuilderEndpoint(IEnumerable<string> lines, string container)
    {
        var fields = lines.Select(line => line.Trim()).ToArray();
        var drivers = fields.Where(line => line.StartsWith("Driver:", StringComparison.Ordinal))
            .Select(line => line["Driver:".Length..].Trim());
        var endpoints = fields.Where(line => line.StartsWith("Endpoint:", StringComparison.Ordinal))
            .Select(line => line["Endpoint:".Length..].Trim());
        return drivers.SequenceEqual(["remote"], StringComparer.Ordinal)
            && endpoints.SequenceEqual(["docker-container://" + container], StringComparer.Ordinal);
    }

    private string ValidUrl(string value)
    {
        if (value is not { Length: >= 12 and <= 512 } || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo) || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || Uri.CheckHostName(uri.Host) != UriHostNameType.Dns || uri.Host is "localhost" or "local"
            || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || _options.AllowedHosts?.Contains(uri.Host, StringComparer.OrdinalIgnoreCase) != true
            || !uri.AbsolutePath.EndsWith(".git", StringComparison.Ordinal)
            || uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            throw new GitBuildProblem("git-build.invalid-repository-url", 400);
        return uri.GetLeftPart(UriPartial.Path);
    }

    private static string ValidRef(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Ref.IsMatch(value) || value.Contains("..", StringComparison.Ordinal)
            || value.Contains("//", StringComparison.Ordinal) || value.EndsWith('/'))
            throw new GitBuildProblem("git-build.invalid-ref", 400);
        return value.StartsWith("refs/", StringComparison.Ordinal) ? value : "refs/heads/" + value;
    }

    private static string ValidPath(string value, bool allowRoot)
    {
        if (allowRoot && value == ".") return value;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value.StartsWith('/') || value.Contains('\\')
            || value.Split('/').Any(part => part is "" or "." or ".." || part.Any(char.IsControl)))
            throw new GitBuildProblem("git-build.invalid-path", 400);
        return value;
    }

    private string? Token(Guid owner, Guid? id)
    {
        if (id is null) return null;
        lock (_gate)
        {
            Ensure();
            var entry = _ledger.Credentials.FirstOrDefault(x => x.Owner == owner && x.Id == id)
                ?? throw new GitBuildProblem("git-build.credential-not-found", 404);
            try { return _protector.Unprotect(entry.ProtectedToken); }
            catch (CryptographicException) { throw new GitBuildProblem("git-build.credential-unavailable", 503); }
        }
    }

    private static Dictionary<string, string> GitEnvironment(string? token)
    {
        var env = new Dictionary<string, string>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_CONFIG_GLOBAL"] = "/dev/null",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_COUNT"] = token is null ? "1" : "2",
            ["GIT_CONFIG_KEY_0"] = "http.followRedirects",
            ["GIT_CONFIG_VALUE_0"] = "false",
        };
        if (token is not null)
        {
            env["GIT_CONFIG_KEY_1"] = "http.extraHeader";
            env["GIT_CONFIG_VALUE_1"] = "Authorization: Basic "
                + Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token));
        }
        return env;
    }

    private async Task<(int ExitCode, List<string> Lines)> RunAsync(string file, IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken,
        Action<IReadOnlyList<string>>? onOutput = null)
    {
        try { return await _commands.RunAsync(file, args, environment, timeout, cancellationToken, onOutput); }
        catch (GitBuildProcessCleanupException)
        {
            lock (_gate) _recoveryRequired = true;
            throw new GitBuildProblem("git-build.process-cleanup-failed", 503);
        }
    }

    private void Append(Guid id, IEnumerable<string> lines, string? token)
    {
        // A collection expression targeting IReadOnlyList can emit a type in this collectible assembly.
        // Receipts and completed requests may be retained by Host callers after the generation releases.
        Update(id, operation => operation with { Logs = operation.Logs.Concat(lines.Select(line => SanitizeLine(line, token)))
            .TakeLast(120).ToArray() });
    }

    private static string SanitizeLine(string line, string? token)
    {
        if (token is not null)
        {
            line = line.Replace(token, "[redacted]", StringComparison.Ordinal);
            line = line.Replace(Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token)),
                "[redacted]", StringComparison.Ordinal);
        }
        line = line.Replace("Authorization:", "[redacted-header]:", StringComparison.OrdinalIgnoreCase);
        line = new string(line.Where(character => !char.IsControl(character) || character == '\t').ToArray());
        return line.Length <= 512 ? line : line[..512];
    }

    private void Update(Guid id, Func<GitBuildOperationDto, GitBuildOperationDto> update) =>
        UpdateEntry(id, entry => entry with { Operation = update(entry.Operation) });

    private void UpdateEntry(Guid id, Func<BuildEntry, BuildEntry> update)
    {
        lock (_gate)
        {
            Ensure();
            var index = Array.FindIndex(_ledger.Builds, entry => entry.Operation.Id == id);
            if (index < 0) throw new GitBuildProblem("git-build.store-unavailable", 503);
            var builds = (BuildEntry[])_ledger.Builds.Clone();
            builds[index] = update(builds[index]);
            Save(_ledger with { Builds = builds });
        }
    }

    private void SaveAuthorized(Ledger next, Func<bool> current)
    {
        var approved = false;
        if (Save(next, () => approved = current())) return;
        if (!approved) throw new GitBuildProblem("git-build.access-revoked", 403);
        // A concurrent ledger replacement is not a controller handoff.
        _unavailable = true;
        throw new GitBuildProblem("git-build.store-unavailable", 503);
    }

    private bool Save(Ledger next, Func<bool>? canCommit = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
            if (bytes.Length > MaximumLedgerBytes) throw new IOException("Git build ledger exceeds capacity.");
            using (var file = new FileStream(_path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes); file.Flush(flushToDisk: true); }
            var nextRevision = Convert.ToHexString(SHA256.HashData(bytes));
            if (canCommit != null)
            {
                var approved = canCommit();
                if (!Matches(_path + ".tmp", nextRevision)) throw new IOException("Git ledger staging changed.");
                if (!approved || !IsCurrent())
                {
                    File.Delete(_path + ".tmp");
                    return false;
                }
            }
            else if (!IsCurrent()) throw new IOException("Git ledger changed before commit.");
            File.Move(_path + ".tmp", _path, overwrite: _revision != null);
            _ledger = next;
            _revision = nextRevision;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _unavailable = true;
            throw new GitBuildProblem("git-build.store-unavailable", 503);
        }
    }

    private void Ensure() { if (_unavailable) throw new GitBuildProblem("git-build.store-unavailable", 503); }
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>
    /// True while a build this process started is still running. The residency coordinator asks this
    /// before releasing the module: cancelling an in-flight build to save idle memory would be a
    /// silent failure, so the release waits instead.
    /// </summary>
    public bool HasActiveWork { get { lock (_gate) return _active.Count > 0; } }

    public bool RequiresRecovery { get { lock (_gate) return _unavailable || _recoveryRequired; } }

    public int ActiveBuildCount { get { lock (_gate) return _active.Count; } }

    public void Dispose() { lock (_gate) { foreach (var source in _active.Values) source.Cancel(); } }
}
