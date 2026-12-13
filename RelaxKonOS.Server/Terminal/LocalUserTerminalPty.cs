using RelaxKonOS.PrivilegedHelper;
using System.Runtime.InteropServices;
using System.Security.Principal;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.ServerModule.Terminal;
using RoyalTerminal.Terminal;

namespace RelaxKonOS.Server.Terminal;

public interface ITerminalExecutionOwner
{
    UserExecutionContext ExecutionOwner { get; }
}

public interface IWorkspaceTerminalPty
{
    TerminalEnvironmentOverrides? WorkspaceEnvironment { get; set; }
    string DefaultWorkingDirectory { get; }
}

/// <summary>Local identity backend, with a freshly constructed target-user environment at each spawn.</summary>
public sealed class LocalUserTerminalPty : IPty, ITerminalExecutionOwner, IWorkspaceTerminalPty, IDisposable, ITerminalPtyLifetime
{
    private readonly IPty _inner;
    private readonly UserExecutionContext _context;
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _stopGate = new();
    private Task? _stop;
    private bool _started;
    private int _exitSignaled;
    public LocalUserTerminalPty(IPty inner, UserExecutionContext context)
    {
        this._inner = OperatingSystem.IsLinux() && inner is UnixPty ? LinuxUserTerminalPty.CreateLocal(context) : inner; this._context = context;
        this._inner.ProcessExited += OnInnerExited;
    }
    private void OnInnerExited(int code)
    { _exited.TrySetResult(code); if (Interlocked.Exchange(ref _exitSignaled, 1) == 0) ProcessExited?.Invoke(code); }
    public TerminalEnvironmentOverrides? WorkspaceEnvironment { get; set; }
    public UserExecutionContext ExecutionOwner => _context;
    public string DefaultWorkingDirectory => _context.Identity.HomeDirectory;
    public bool IsRunning => _inner.IsRunning;
    public int ChildPid => _inner.ChildPid;
    public event Action<byte[], int>? DataReceived { add => _inner.DataReceived += value; remove => _inner.DataReceived -= value; }
    public event Action<int>? ProcessExited;
    public void Start(string? shell, int columns, int rows, string? workingDirectory, Dictionary<string, string>? environment, IReadOnlyList<string>? arguments)
    {
        if (environment is not null) throw new InvalidOperationException("terminal.environment_must_be_resolved");
        Dictionary<string, string> baseline;
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new InvalidOperationException("terminal.nonprivileged_identity_required");
            if (identity.User?.Value != _context.Identity.StableIdentity) throw new InvalidOperationException("terminal.identity_mismatch");
            baseline = TerminalUserEnvironment.Windows(identity.AccessToken, _context.Identity.HomeDirectory);
            if (string.IsNullOrWhiteSpace(shell) || shell == "powershell") shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        }
        else if (OperatingSystem.IsLinux())
        {
            if (geteuid() == 0) throw new InvalidOperationException("terminal.nonprivileged_identity_required");
            if (geteuid().ToString(System.Globalization.CultureInfo.InvariantCulture) != _context.Identity.StableIdentity) throw new InvalidOperationException("terminal.identity_mismatch");
            if (string.IsNullOrWhiteSpace(shell) || shell == "bash") shell = "/bin/bash";
            baseline = TerminalUserEnvironment.Linux(_context.Identity.HomeDirectory, _context.Identity.CanonicalAccount, shell!);
        }
        else throw new PlatformNotSupportedException();
        var overrides = WorkspaceEnvironment ?? new TerminalEnvironmentOverrides([], EnvironmentPathMode.Append);
        _started = true;
        if (_inner is LinuxUserTerminalPty worker)
        {
            worker.WorkspaceEnvironment = overrides;
            worker.Start(shell, columns, rows, workingDirectory ?? DefaultWorkingDirectory, null, arguments);
        }
        else _inner.Start(shell, columns, rows, workingDirectory ?? DefaultWorkingDirectory, overrides.Apply(baseline, OperatingSystem.IsWindows()), arguments);
        WorkspaceEnvironment = null;
    }
    public void Write(byte[] data, int offset, int count) => _inner.Write(data, offset, count);
    public void Write(string text) => _inner.Write(text);
    public void Resize(int columns, int rows) => _inner.Resize(columns, rows);
    public void Resize(int columns, int rows, int widthPixels, int heightPixels) => _inner.Resize(columns, rows, widthPixels, heightPixels);
    public void Stop() { WorkspaceEnvironment = null; _inner.Stop(); }
    public void Dispose() { Stop(); (_inner as IDisposable)?.Dispose(); }
    public Task StopAsync()
    {
        lock (_stopGate) return _stop ??= Task.Run(async () =>
        {
            Stop();
            if (_inner is ITerminalPtyLifetime lifetime) await lifetime.StopAsync();
            else if (_started) await _exited.Task;
            (_inner as IDisposable)?.Dispose();
            if (_started) OnInnerExited(_exited.Task.IsCompletedSuccessfully ? _exited.Task.Result : -1);
            _inner.ProcessExited -= OnInnerExited;
        });
    }
    [DllImport("libc")] private static extern uint geteuid();
}
