using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.WebServers;
using RelaxKonOS.App.WebServers.Views;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

internal static class NativeSitesChecks
{
    public static void Run()
    {
        NativeSiteCapabilityChecks.Run();
        var authorized = true;
        var language = CurrentNginxChecks.Language;
        var delayed = new TaskCompletionSource<Observation<WebServerSiteItem>>();
        var site = new WebServerSiteItem("ns_" + new string('a', 64), null, [], [], [], [], true, []);
        static Observation<WebServerSiteItem> Result(bool partial, params WebServerSiteItem[] sites) =>
            new(ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("nginx.config", ObservationSourceStatus.Succeeded,
                    partial ? [new("nginx.config", "nginx.unreadable", true)] : [])]), sites);
        using var vm = new NativeSitesViewModel(language, () => authorized, (id, ct) => id switch
        {
            "slow" => delayed.Task,
            "partial" => Task.FromResult(Result(true, site)),
            "incomplete" => Task.FromResult(Result(true)),
            "offline" => Task.FromException<Observation<WebServerSiteItem>>(new IOException("sensitive path")),
            _ => Task.FromResult(Result(false))
        });
        var view = new NativeSitesView { DataContext = vm };
        var slow = vm.SelectAsync("slow");
        vm.SelectAsync("partial").GetAwaiter().GetResult();
        delayed.SetResult(Result(false));
        Dispatcher.UIThread.RunJobs();
        slow.GetAwaiter().GetResult();
        view.Measure(new Size(320, 240));
        view.Arrange(new Rect(0, 0, 320, 240));
        Dispatcher.UIThread.RunJobs();
        if (view.FindControl<Button>("Refresh")?.Content as string != WebServerLocalization.Resolve(language, "webservers.refresh"))
            throw new InvalidOperationException("Missing localization for the native refresh action.");
        if (vm.Rows is not [{ ExplicitTls: true }] || vm.IsLoading ||
            vm.Message != WebServerLocalization.Resolve(language, "webservers.native.partial"))
            throw new InvalidOperationException("Late empty response displaced the selected instance.");
        vm.SelectAsync("incomplete").GetAwaiter().GetResult();
        var partial = vm.Message;
        vm.SelectAsync("empty").GetAwaiter().GetResult();
        if (partial == vm.Message || vm.Message != WebServerLocalization.Resolve(language, "webservers.native.empty"))
            throw new InvalidOperationException("An incomplete observation must not imply absence.");
        vm.SelectAsync("offline").GetAwaiter().GetResult();
        if (vm.Message.Contains("sensitive") || vm.Rows.Count != 0 || vm.IsLoading)
            throw new InvalidOperationException("Read failure leaked private information.");
        vm.SelectAsync("partial").GetAwaiter().GetResult();
        authorized = false;
        vm.RefreshLanguage();
        if (vm.Rows.Count != 0 || vm.Message.Length != 0) throw new InvalidOperationException("Revoked facts remain visible.");
        Console.WriteLine("Nginx read-only client states and late results passed.");
    }
}
