using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Client.Services;
using RelaxKonOS.App.Settings;
using System.Diagnostics;
using System.Globalization;
using RelaxKonOS.Protocol.Workspace;
if (args is [var mode, var hostMount, var hostNetwork, var serverUid, var socketGid]
    && mode is "--linux-system-proxy-live-only" or "--linux-system-proxy-live-worker" or "--linux-system-proxy-live-denied"
        or "--linux-system-proxy-live-guard" or "--linux-system-proxy-live-tracked-write" or "--linux-system-proxy-live-tracked-read")
{
    await LinuxSystemProxyLiveChecks.RunAsync(hostMount, hostNetwork, mode,
        uint.Parse(serverUid, CultureInfo.InvariantCulture), uint.Parse(socketGid, CultureInfo.InvariantCulture));
    return;
}
LinuxSystemProxyChecks.Run();
if (args.Contains("--linux-system-proxy-only")) return;
if (SystemLanguageResolver.Resolve(CultureInfo.GetCultureInfo("zh-TW")) != "zh-CN"
    || SystemLanguageResolver.Resolve(CultureInfo.GetCultureInfo("ja-JP")) != "ja-JP"
    || SystemLanguageResolver.Resolve(CultureInfo.GetCultureInfo("fr-FR")) != "en-US"
    || !SystemLanguageResolver.IsFollowSystem(WorkspacePreferencesDto.LanguageFollowSystem))
    throw new Exception("Follow-system language mapping failed.");
var navigation = new SettingsNavigationState();
navigation.Remember(new SettingsNavigationLocation("personalization/colors", "强调色"));
navigation.Remember(new SettingsNavigationLocation("personalization/colors", "palette"));
var latest = new SettingsNavigationLocation("system", "") { SettingId = "host.name" };
var palette = new SettingsNavigationLocation("personalization/colors", "palette");
var accent = new SettingsNavigationLocation("personalization/colors", "强调色");
SettingsNavigationLocation? Move(bool forward, SettingsNavigationLocation current) =>
    navigation.Move(forward, current, _ => SettingsPageSelection.Opened);
if (Move(false, latest) != palette || Move(false, palette) != accent || navigation.CanGoBack)
    throw new Exception("Back navigation lost same-page search context or ordering.");
if (Move(true, accent) != palette || Move(true, palette) != latest || navigation.CanGoForward)
    throw new Exception("Forward navigation lost search context or ordering.");
Move(false, latest);
navigation.Remember(new SettingsNavigationLocation("system", "hostname"));
if (navigation.CanGoForward) throw new Exception("New navigation retained the forward branch.");
Move(false, latest);
navigation.ClearHistory();
if (navigation.CanGoBack || navigation.CanGoForward) throw new Exception("Connection changes retained old navigation context.");
navigation.Remember(new SettingsNavigationLocation("system", "retained"));
navigation.Remember(new SettingsNavigationLocation("network/adapter/removed", "stale"));
if (navigation.Move(false, latest, _ => SettingsPageSelection.Blocked) != null ||
    !navigation.CanGoBack || navigation.CanGoForward)
    throw new Exception("A temporary navigation guard consumed a visit.");
var attempts = new List<string>();
var reached = navigation.Move(false, latest, route =>
{
    attempts.Add(route);
    return route == "system" ? SettingsPageSelection.Opened : SettingsPageSelection.Missing;
});
if (reached?.SearchQuery != "retained" || !attempts.SequenceEqual(["network/adapter/removed", "system"]) ||
    navigation.CanGoBack || Move(true, reached) != latest || navigation.CanGoForward)
    throw new Exception("Skipping a missing adapter must record the origin exactly once.");
navigation.ClearHistory();
navigation.Remember(new SettingsNavigationLocation("apps/detail/removed", "obsolete"));
if (navigation.Move(false, latest, _ => SettingsPageSelection.Missing) != null ||
    navigation.CanGoBack || navigation.CanGoForward)
    throw new Exception("Exhausting unavailable routes left a phantom page.");
Console.WriteLine("Settings navigation: search queries, back, forward, branching and connection reset passed.");
var entries = Enumerable.Range(0, 200).Select(i => new SettingsSearchEntry($"setting.{i}", "system",
    $"Environment {i}", "System", "HostMachine", i % 2 == 0 ? "HelperUnavailable" : "",
    $"environment {i} PATH 路径 环境变量 パス 環境変数")).ToArray();
navigation.ReplaceSearchEntries([entries[0]]);
if (navigation.FindTarget("system", "setting.0") != entries[0] || navigation.FindTarget("other", "setting.0") != null)
    throw new Exception("History lookup ignored the current page.");
navigation.ReplaceSearchEntries([entries[1]]);
if (navigation.FindTarget("system", "setting.0") != null)
    throw new Exception("History lookup revealed a removed setting.");
navigation.ReplaceSearchEntries(entries);
foreach (var term in new[] { "path", "路径", "環境変数" })
    if (navigation.Search(term).Count != 200) throw new Exception("alias or case search failed");
if (navigation.Search("PATH 199").Single().SettingId != "setting.199") throw new Exception("multi-term search failed");
if (navigation.Search("PATH").Count(e => e.Reason == "HelperUnavailable") != 100) throw new Exception("unavailable entries disappeared");
if (navigation.Search(" ").Count != 0 || navigation.Search("no-match").Count != 0) throw new Exception("empty result failed");
for (var i = 0; i < 50; i++) navigation.Search("PATH");
var timings = new double[1000];
for (var i = 0; i < timings.Length; i++)
{
    var start = Stopwatch.GetTimestamp();
    navigation.Search("PATH");
    timings[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}
Array.Sort(timings);
Console.WriteLine($"200 entries, 1000 cached queries: p95={timings[949]:F3} ms, max={timings[^1]:F3} ms; alias/case/multi-term/unavailable/empty checks passed. No UI rendering measured.");

HostIdentityChecks.Run();
EnvironmentChecks.Run();
WorkloadEnvironmentChecks.Run();
LinuxEnvironmentOperationChecks.Run();
SystemStyleChecks.Run();
await SettingsCliChecks.RunAsync();
