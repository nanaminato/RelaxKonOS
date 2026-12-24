using Avalonia.Threading;
using RelaxKonOS.Client.Services;

internal static class FirewallWorkspaceChecks
{
    public static void Run(ShellSettings settings)
    {
        var saved = settings.Language;
        try
        {
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language;
                Dispatcher.UIThread.RunJobs();
                FirewallObservationViewChecks.Layout();
            }
        }
        finally
        {
            settings.Language = saved;
            Dispatcher.UIThread.RunJobs();
        }
    }
}
