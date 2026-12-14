using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using RelaxKonOS.Runtime;
using System.Globalization;
using System.Reflection;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Settings;

internal static class RemoteClockChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization, IServiceProvider services)
    {
        var authenticated = true;
        var failed = false;
        var connection = new HostSettingsConnection("clock-test", Guid.NewGuid(), Guid.NewGuid());
        var observed = new DateTimeOffset(2032, 2, 3, 23, 47, 0, TimeSpan.Zero);
        var session = DispatchProxy.Create<IAuthSession, RemoteClockProxy>();
        ((RemoteClockProxy)session).Handler = (method, _) => method.Name == "get_State"
            ? (authenticated ? AuthSessionState.Authenticated : AuthSessionState.Unauthenticated) : null;
        TaskCompletionSource<HostTimeSnapshot>? pending = null;
        CancellationToken activeToken = default;
        Task<HostTimeSnapshot> Read(CancellationToken token)
        {
            activeToken = token;
            return pending?.Task ?? (failed ? Task.FromException<HostTimeSnapshot>(new HttpRequestException("offline"))
                : Task.FromResult(new HostTimeSnapshot(new("Pacific/Kiritimati", [], "test", observed, "test"),
                    new("host/time", SettingsScope.HostMachine), new(SettingsCapabilityState.Available))));
        }
        var time = DispatchProxy.Create<IHostTimeService, RemoteClockProxy>();
        ((RemoteClockProxy)time).Handler = (method, args) => method.Name switch
        {
            "CaptureConnection" => connection,
            "IsCurrent" => authenticated,
            "ReadAsync" => Read((CancellationToken)args![1]!),
            _ => throw new InvalidOperationException(method.Name)
        };
        DesktopShellViewModel Create()
        {
            var windows = new RelaxKonOS.WindowManager.WindowManager();
            return new(windows, new ApplicationManager(windows, services), settings, localization,
                session, new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)), () => { },
                null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, time, null);
        }
        var expected = TimeZoneInfo.ConvertTime(observed, TimeZoneInfo.FindSystemTimeZoneById("Pacific/Kiritimati"));
        var vm = Create();
        var culture = CultureInfo.GetCultureInfo(localization.CurrentLanguage);
        if (vm.Clock != expected.ToString(settings.TimeFormat == "12h" ? "h:mm tt" : "HH:mm", culture)
            || vm.DateText != expected.ToString(string.IsNullOrWhiteSpace(settings.DateFormat) ? "M/d ddd" : settings.DateFormat, culture))
            throw new InvalidOperationException("Taskbar must use server time and zone, including the next-day date.");
        if (vm.FullDateText != expected.ToString("D", culture))
            throw new InvalidOperationException("Clock details must show the full server date.");
        if (vm.HostZoneText != "UTC+14:00 · Pacific/Kiritimati")
            throw new InvalidOperationException("Clock details must use the host offset and zone.");
        foreach (var reject in new[] { false, true })
        {
            var old = pending = new();
            vm.ResetHostClock();
            var token = activeToken;
            if (vm is not { Clock: "—:—", DateText: "—", FullDateText: "—", HostZoneText: "" })
                throw new InvalidOperationException("Changing servers must immediately clear all clock fields.");
            pending = null;
            observed = observed.AddDays(1);
            vm.ResetHostClock();
            if (!token.IsCancellationRequested || vm.FullDateText != expected.AddDays(1).ToString("D", culture))
                throw new InvalidOperationException("New clock synchronization waited for the old request.");
            if (reject) old.SetException(new HttpRequestException("late failure"));
            else old.SetResult(new(new("UTC", [], "old", observed.AddDays(-1), "old"),
                new("host/time", SettingsScope.HostMachine), new(SettingsCapabilityState.Available)));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (vm.FullDateText != expected.AddDays(1).ToString("D", culture) || vm.HostZoneText != "UTC+14:00 · Pacific/Kiritimati")
                throw new InvalidOperationException("A late clock result changed the current host.");
            expected = expected.AddDays(1);
        }
        Console.WriteLine("PASS: Clock replacement cancels pending reads and ignores late success and failure.");
        failed = true;
        if (Create() is not { Clock: "—:—", HostZoneText: "", FullDateText: "—" }) throw new InvalidOperationException("Failed synchronization must not show local time.");
        authenticated = false;
        if (Create() is not { Clock: "—:—", HostZoneText: "", FullDateText: "—" }) throw new InvalidOperationException("Disconnected clock must not show local time.");
        Console.WriteLine("PASS: Taskbar uses remote time/time zone and hides local time on failure or disconnect.");
    }
}

public class RemoteClockProxy : DispatchProxy
{
    public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
}
