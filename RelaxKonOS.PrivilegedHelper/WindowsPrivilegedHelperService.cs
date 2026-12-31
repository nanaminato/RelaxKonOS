using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Runtime.Versioning;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>Production LocalSystem host. Transport and privileged operations live outside the service lifecycle.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPrivilegedHelperService : ServiceBase
{
    private readonly WindowsHelperServiceConfiguration _configuration;
    private WindowsPrivilegedPipeServer? _pipeServer;
    private WindowsPrivilegedPipeServer? _expiryServer;
    private WindowsPrivilegedPipeServer? _tunnelServer;
    private WindowsUserExecutionPipeServer? _userExecutionPipeServer;
    private WindowsModuleHostPipeServer? _moduleHostPipeServer;

    private WindowsPrivilegedHelperService(WindowsHelperServiceConfiguration configuration)
    {
        ServiceName = configuration.ServiceName;
        CanStop = true;
        AutoLog = true;
        _configuration = configuration;
    }

    public static void Run(string[] args)
    {
        var pathIndex = Array.FindIndex(args, argument => string.Equals(argument, "--config", StringComparison.Ordinal));
        if (pathIndex < 0 || pathIndex + 1 >= args.Length) throw new InvalidOperationException("--config is required for the Windows Helper service.");
        var path = Path.GetFullPath(args[pathIndex + 1]);
        var json = File.ReadAllText(path);
        // Mirror of the console host's guard. developerUserSids only authorizes clients for the
        // console host; the deployed service authorizes the installed Server service SID. Rejecting
        // the field here keeps it from being silently ignored in a helper.json that someone
        // extended by hand.
        using (var document = JsonDocument.Parse(json))
        {
            if (document.RootElement.EnumerateObject().Any(property =>
                    property.Name.Equals("developerUserSids", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("developerUserSids is a console debugging option and cannot be configured for the deployed Helper service.");
            // The Server picks which process serves ordinary user operations; the Helper only decides
            // whether it listens at all, through enableWindowsUserExecution. Seeing the Server's key
            // here means a Server configuration leaked into a Helper configuration, and ignoring it
            // would leave the two sides disagreeing about who executes.
            if (document.RootElement.EnumerateObject().Any(property =>
                    property.Name.Equals("userExecutionBackend", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("userExecutionBackend is a Server option; the Helper selects its user-execution pipe with enableWindowsUserExecution.");
        }        var configuration = JsonSerializer.Deserialize<WindowsHelperServiceConfiguration>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Windows Helper configuration is invalid.");
        configuration.Validate();
        configuration.VerifyCurrentExecutable();
        if (configuration.PersonalOwnerSid is not null)
            WindowsMihomoServiceManager.ConfigurePersonalRoot(configuration.PersonalProxyRoot!);
        ServiceBase.Run(new WindowsPrivilegedHelperService(configuration));
    }

    protected override void OnStart(string[] args)
    {
        _pipeServer = new WindowsPrivilegedPipeServer(_configuration.ToPipeConfiguration(), exception =>
            EventLog.WriteEntry(ServiceName, $"Privileged Helper pipe request failed: {exception.GetType().Name}", EventLogEntryType.Warning));
        _pipeServer.Start();
        if (_configuration.ProxyExpiry is { } expiry)
        {
            _expiryServer = new WindowsPrivilegedPipeServer(new WindowsHelperPipeConfiguration(
                _configuration.PipeName + "-proxy-expiry", expiry.SharedSecret, [], [], expiry.ServiceSid),
                error => EventLog.WriteEntry(ServiceName, $"Proxy expiry request failed: {error.GetType().Name}", EventLogEntryType.Warning),
                expiryOnly: true);
            _expiryServer.Start();
        }
        if (_configuration.TunnelWatch is { } watch)
        {
            var root = _configuration.ToPipeConfiguration().WindowsRuntimes!.PrivateRoot;
            _tunnelServer = new WindowsPrivilegedPipeServer(new WindowsHelperPipeConfiguration(
                _configuration.PipeName + "-tunnel-watch", watch.SharedSecret, [], [], WindowsTunnelWatchChannel.Sid),
                error => EventLog.WriteEntry(ServiceName, $"Tunnel watch request failed: {error.GetType().Name}", EventLogEntryType.Warning),
                tunnelWatch: new WindowsTunnelWatchProbe(watch.ServiceId, root));
            _tunnelServer.Start();
        }
        if (_configuration.ModuleHosts is not null)
        {
            _moduleHostPipeServer = new WindowsModuleHostPipeServer(_configuration.ToPipeConfiguration(), exception =>
                EventLog.WriteEntry(ServiceName, $"ModuleHost launch request failed: {exception.GetType().Name}", EventLogEntryType.Warning));
            _moduleHostPipeServer.Start();
        }
        if (_configuration.EnableWindowsUserExecution)
        {
            _userExecutionPipeServer = new WindowsUserExecutionPipeServer(_configuration.ToPipeConfiguration(), exception =>
                EventLog.WriteEntry(ServiceName, $"User-execution Helper pipe request failed: {exception.GetType().Name}", EventLogEntryType.Warning));
            _userExecutionPipeServer.Start();
        }
    }

    protected override void OnStop()
    {
        if (_moduleHostPipeServer is not null) _moduleHostPipeServer.StopAsync().GetAwaiter().GetResult();
        if (_tunnelServer is not null) _tunnelServer.StopAsync().GetAwaiter().GetResult();
        if (_expiryServer is not null) _expiryServer.StopAsync().GetAwaiter().GetResult();
        if (_pipeServer is not null) _pipeServer.StopAsync().GetAwaiter().GetResult();
        if (_userExecutionPipeServer is not null) _userExecutionPipeServer.StopAsync().GetAwaiter().GetResult();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _moduleHostPipeServer is not null) _moduleHostPipeServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (disposing && _userExecutionPipeServer is not null) _userExecutionPipeServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (disposing && _tunnelServer is not null) _tunnelServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (disposing && _expiryServer is not null) _expiryServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (disposing && _pipeServer is not null) _pipeServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }
}

public sealed record WindowsProxyExpiryChannel(string ServiceSid, string SharedSecret);

[SupportedOSPlatform("windows")]
public sealed record WindowsHelperServiceConfiguration(string PipeName, string SharedSecret, string ServerServiceSid,
    IReadOnlyList<string> FileAllowedRoots, IReadOnlyList<string> AllowedServiceIds, string HelperExecutableSha256,
    bool EnableWindowsUserExecution = false, int UserExecutionTimeoutSeconds = 25,
    string? NginxRoot = null, string? RuntimePrivateRoot = null,
    IReadOnlyList<string>? RuntimeArchiveRoots = null, IReadOnlyList<WindowsFrpRelease>? FrpReleases = null,
    string ServiceName = "RelaxKonOSPrivilegedHelper", string? PersonalOwnerSid = null, string? PersonalProxyRoot = null, IReadOnlyList<WindowsNginxRelease>? NginxReleases = null, WindowsModuleHostPolicy? ModuleHosts = null, WindowsProxyExpiryChannel? ProxyExpiry = null,
    IReadOnlyList<string>? NginxTlsRoots = null, WindowsTunnelWatchChannel? TunnelWatch = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(PipeName) || UserExecutionProtocol.WindowsPipeName(PipeName).Length > 128 || string.IsNullOrWhiteSpace(ServerServiceSid)
            || FileAllowedRoots.Count == 0 || FileAllowedRoots.Any(root => string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            || AllowedServiceIds.Count == 0 || AllowedServiceIds.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 256)
            || UserExecutionTimeoutSeconds is < 1 or > 120
            || string.IsNullOrWhiteSpace(HelperExecutableSha256) || !System.Text.RegularExpressions.Regex.IsMatch(HelperExecutableSha256, "^[0-9a-fA-F]{64}$"))
            throw new InvalidOperationException("Windows Helper configuration is incomplete.");
        if (Convert.FromBase64String(SharedSecret).Length < 32) throw new InvalidOperationException("Windows Helper secret is too short.");
        _ = new SecurityIdentifier(ServerServiceSid);
        if (ProxyExpiry is { } expiry)
        {
            var sid = new SecurityIdentifier(expiry.ServiceSid);
            var key = Convert.FromBase64String(expiry.SharedSecret);
            if (PersonalOwnerSid is not null || !sid.Value.StartsWith("S-1-5-80-", StringComparison.Ordinal)
                || sid.Equals(new SecurityIdentifier(ServerServiceSid)) || key.Length < 32
                || CryptographicOperations.FixedTimeEquals(key, Convert.FromBase64String(SharedSecret)))
                throw new InvalidOperationException("The expiry service must use a separate system service SID and pipe key.");
        }
        if (TunnelWatch is { } watch)
        {
            var key = Convert.FromBase64String(watch.SharedSecret);
            var sid = new SecurityIdentifier(WindowsTunnelWatchChannel.Sid);
            if (PersonalOwnerSid is not null || watch.ServiceId == Guid.Empty || key.Length < 32 ||
                sid.Equals(new SecurityIdentifier(ServerServiceSid)) ||
                CryptographicOperations.FixedTimeEquals(key, Convert.FromBase64String(SharedSecret)) ||
                ProxyExpiry is { } other && (sid.Equals(new SecurityIdentifier(other.ServiceSid)) ||
                    CryptographicOperations.FixedTimeEquals(key, Convert.FromBase64String(other.SharedSecret))))
                throw new InvalidOperationException("Tunnel watch requires one service ID and independent system service credentials.");
        }
        if (PersonalOwnerSid is not null)
        {
            if (!WindowsPlatformInfo.IsWindowsWorkstation() || PersonalOwnerSid != ServerServiceSid
                || !PersonalOwnerSid.StartsWith("S-1-5-21-", StringComparison.Ordinal)
                || ServiceName != "RelaxKonOSPersonalHelper-" + PersonalOwnerSid
                || string.IsNullOrWhiteSpace(PersonalProxyRoot) || !Path.IsPathFullyQualified(PersonalProxyRoot))
                throw new InvalidOperationException("Personal Helper must be bound to a workstation owner and its own service.");
        }
        else if (ServiceName != "RelaxKonOSPrivilegedHelper" || PersonalProxyRoot is not null)
            throw new InvalidOperationException("System Helper service identity cannot be changed.");
        WindowsManagedRuntimePolicy.Create(NginxRoot, RuntimePrivateRoot, RuntimeArchiveRoots, [], FrpReleases, NginxReleases, NginxTlsRoots).Validate();
        ModuleHosts?.Validate();
    }

    internal WindowsHelperPipeConfiguration ToPipeConfiguration()
        => new(PipeName, SharedSecret, FileAllowedRoots, AllowedServiceIds, ServerServiceSid,
            UserExecutionTimeoutSeconds: UserExecutionTimeoutSeconds,
            WindowsRuntimes: WindowsManagedRuntimePolicy.Create(NginxRoot, RuntimePrivateRoot, RuntimeArchiveRoots, [ServerServiceSid], FrpReleases, NginxReleases, NginxTlsRoots)
                with { NativeNginxPublication = PersonalOwnerSid == null && ServiceName == "RelaxKonOSPrivilegedHelper" },
            PersonalOwnerSid: PersonalOwnerSid, ModuleHosts: ModuleHosts);

    public void VerifyCurrentExecutable()
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            throw new InvalidOperationException("Windows Helper executable is unavailable.");
        var expected = Convert.FromHexString(HelperExecutableSha256);
        using var stream = File.OpenRead(executable);
        var actual = SHA256.HashData(stream);
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
            throw new InvalidOperationException("Windows Helper executable integrity verification failed.");
    }
}
