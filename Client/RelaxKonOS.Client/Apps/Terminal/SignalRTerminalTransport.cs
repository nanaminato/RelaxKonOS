using Microsoft.AspNetCore.SignalR.Client;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Protocol.Hubs;
using RoyalTerminal.Terminal;

namespace RelaxKonOS.Client.Apps.Terminal;

/// <summary>
/// RoyalTerminal <see cref="ITerminalTransport"/> 的 SignalR 实现：把终端 I/O 桥接到 RelaxKonOS Server 的
/// Terminal Hub。服务端是 PTY 哑中继——本传输只搬运原始字节，VT 渲染由客户端 <c>TerminalControl</c> 完成。
/// </summary>
/// <remarks>
/// <b>断开语义</b>：<see cref="StopAsync"/> 只关闭连接，<b>不</b>调用服务端 <c>CloseSession</c>，故 PTY 存活
/// （用于关窗切换会话 / 桌面关闭 / 网络掉线 —— 再次登录可恢复）。<see cref="KillAsync"/> 才显式终止服务端会话
/// （对应"断开"按钮 / 关闭终端窗口）。
/// </remarks>
public sealed class SignalRTerminalTransport : ITerminalTransport
{
    private readonly SignalRTransportOptions _options;
    private HubConnection? _conn;
    private int _started;

    private volatile bool _running;
    private volatile bool _ended;
    public bool IsRunning => _running && !_ended;
    private bool CanSend => IsRunning && _options.IsCurrent?.Invoke() != false;

    /// <summary>最近一次 <see cref="StartAsync"/> 附加到的服务端会话 ID（用于列表/切换/恢复）。</summary>
    public string? SessionId { get; private set; }

    // ITerminalTransport events: (buffer, count) 与 exitCode，与服务端 IPty 对齐。
    public event Action<byte[], int>? DataReceived;
    public event Action<int>? ProcessExited;

    public SignalRTerminalTransport(SignalRTransportOptions options) => _options = options;

    public async ValueTask StartAsync(ITerminalTransportOptions options, CancellationToken cancellationToken)
    {
        if (options is not SignalRTransportOptions opts)
            throw new ArgumentException($"Expected {nameof(SignalRTransportOptions)}.", nameof(options));

        if (Interlocked.Exchange(ref _started, 1) != 0 || _ended || opts.IsCurrent?.Invoke() == false)
            throw new InvalidOperationException("terminal.connection_expired");
        var conn = _conn = TerminalHubConnection.Build(opts);
        bool Current() => ReferenceEquals(conn, _conn) && !_ended && opts.IsCurrent?.Invoke() != false;
        void RequireCurrent()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("terminal.connection_expired");
        }

        conn.On<byte[]>(TerminalHubEvents.OnOutput, data =>
        {
            if (Current()) DataReceived?.Invoke(data, data.Length);
        });
        conn.On<int>(TerminalHubEvents.OnProcessExited, code =>
        {
            if (!Current()) return;
            _ended = true;
            ProcessExited?.Invoke(code);
        });
        conn.Closed += _ =>
        {
            if (Current())
            {
                _ended = true;
                opts.NotifyDisconnected();
            }
            return Task.CompletedTask;
        };

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            RequireCurrent();
            await conn.StartAsync(cancellationToken).ConfigureAwait(false);
            RequireCurrent();
            AttachTerminalResponse response;
            if (opts.SessionId is { } existing)
            {
                var available = await conn.InvokeAsync<List<TerminalSessionInfo>>(
                    TerminalHubMethods.ListSessions, cancellationToken).ConfigureAwait(false);
                RequireCurrent();
                if (!available.Any(item => item.SessionId == existing && !item.HasExited && item.IsAdministrator == opts.IsAdministrator))
                    throw new InvalidOperationException("terminal.session_not_found");
                response = await conn.InvokeAsync<AttachTerminalResponse>(
                    TerminalHubMethods.AttachExisting, existing, cancellationToken).ConfigureAwait(false);
                if (response.Created || response.SessionId != existing)
                    throw new InvalidOperationException("terminal.session_mismatch");
            }
            else
            {
                var request = new StartTerminalRequest(opts.Dimensions.Columns, opts.Dimensions.Rows,
                    opts.Dimensions.WidthPixels, opts.Dimensions.HeightPixels, opts.Shell, opts.WorkingDirectory);
                response = await conn.InvokeAsync<AttachTerminalResponse>(
                    opts.IsAdministrator ? TerminalHubMethods.StartAdministrator : TerminalHubMethods.Start,
                    request, (string?)null, cancellationToken).ConfigureAwait(false);
                if (!response.Created || string.IsNullOrWhiteSpace(response.SessionId))
                    throw new InvalidOperationException("terminal.session_mismatch");
            }
            RequireCurrent();
            SessionId = response.SessionId;

            _running = true;
            stopwatch.Stop();
            if (opts.Diagnostics is not null)
                TerminalHubConnection.Record(opts.Diagnostics, TerminalHubMethods.Start, stopwatch.Elapsed, NetworkDiagnosticOutcome.Succeeded);
        }
        catch (Exception exception)
        {
            _ended = true;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _conn, null, conn), conn))
            {
                try { await conn.DisposeAsync().ConfigureAwait(false); }
                catch { /* Preserve the original attachment failure. */ }
            }
            stopwatch.Stop();
            if (opts.Diagnostics is not null)
                TerminalHubConnection.Record(opts.Diagnostics, TerminalHubMethods.Start, stopwatch.Elapsed,
                    exception is OperationCanceledException ? NetworkDiagnosticOutcome.Cancelled : NetworkDiagnosticOutcome.TransportError,
                    NetworkDiagnosticsService.ErrorKind(exception));
            throw;
        }
    }

    public void SendInput(ReadOnlySpan<byte> utf8)
    {
        var conn = _conn;
        if (!CanSend || conn is null || conn.State != HubConnectionState.Connected) return;
        Fire(conn.InvokeAsync(TerminalHubMethods.Input, utf8.ToArray()));
    }

    public void Resize(TerminalSessionDimensions dimensions)
    {
        var conn = _conn;
        if (!CanSend || conn is null || conn.State != HubConnectionState.Connected) return;
        Fire(conn.InvokeAsync(TerminalHubMethods.Resize,
            dimensions.Columns, dimensions.Rows, dimensions.WidthPixels, dimensions.HeightPixels));
    }

    /// <summary>关闭连接但<b>不</b>终止服务端会话（PTY 存活，供再次登录恢复）。用于关窗 / 切换会话 / 桌面关闭。</summary>
    public async ValueTask StopAsync()
    {
        _ended = true;
        var conn = _conn;
        if (conn is null) return;
        try { await conn.StopAsync().ConfigureAwait(false); } catch { /* best effort */ }
        if (_options.Diagnostics is not null)
            TerminalHubConnection.Record(_options.Diagnostics, "Stop", TimeSpan.Zero, NetworkDiagnosticOutcome.Succeeded);
    }

    /// <summary>显式终止服务端会话（按会话 ID 杀 PTY 并从注册表移除）。对应"断开"按钮 / 关闭终端窗口。</summary>
    public async ValueTask KillAsync()
    {
        if (!CanSend) { await StopAsync().ConfigureAwait(false); return; }
        _ended = true;
        var conn = _conn;
        var sessionId = SessionId;
        if (conn is null || sessionId is null) return;
        try { await conn.InvokeAsync(TerminalHubMethods.CloseSession, sessionId).ConfigureAwait(false); } catch { /* best effort */ }
        try { await conn.StopAsync().ConfigureAwait(false); } catch { /* best effort */ }
        if (_options.Diagnostics is not null)
            TerminalHubConnection.Record(_options.Diagnostics, TerminalHubMethods.CloseSession, TimeSpan.Zero, NetworkDiagnosticOutcome.Succeeded);
    }

    /// <summary>用当前活动连接拉取会话列表（需已 <see cref="StartAsync"/>）。</summary>
    public async Task<List<TerminalSessionInfo>> ListSessionsAsync(CancellationToken ct = default)
    {
        var conn = _conn;
        if (!CanSend || conn is null || conn.State != HubConnectionState.Connected)
            return new List<TerminalSessionInfo>();
        var result = await conn.InvokeAsync<List<TerminalSessionInfo>>(
            TerminalHubMethods.ListSessions, ct).ConfigureAwait(false);
        return CanSend && ReferenceEquals(conn, _conn) ? result : [];
    }

    public void Dispose()
    {
        _ended = true;
        var conn = Interlocked.Exchange(ref _conn, null);
        if (conn is not null)
            Fire(conn.DisposeAsync().AsTask());
    }

    /// <summary>观测但不抛出 fire-and-forget 任务的异常（连接断开时 InvokeAsync 可能 fault）。</summary>
    private static void Fire(Task t) =>
        _ = t.ContinueWith(x => { _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
}
