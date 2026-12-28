using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Guardian.Agent;

if (args is ["--check-uninstall", ..])
{
    Environment.ExitCode = WorkloadJournal.CheckUninstall(args);
    return;
}

if (args is ["--workload-host"])
{
    await WorkloadHost.RunAsync();
    return;
}

if (args.Length > 0 && args[0] is "--inspect-interrupted-workloads" or "--retire-interrupted-workload")
{
    Environment.ExitCode = WorkloadJournal.ReconcileOffline(args);
    return;
}

var options = GuardianAgentOptions.Load(args);
if (string.IsNullOrWhiteSpace(options.SharedSecret))
    throw new InvalidOperationException("RELAXKONOS_GUARDIAN_SHARED_SECRET must be configured for the Guardian Agent.");

// Acquire ownership before either supervisor can replay work, even when two
// launchers use different IPC names for the same state directory.
Directory.CreateDirectory(options.DataDirectory);
using var ownership = new FileStream(Path.Combine(options.DataDirectory, ".owner.lock"),
    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

var builder = Host.CreateApplicationBuilder(args);
// These lifetimes activate only when launched by the corresponding service manager.
// The same executable remains convenient to run interactively during development.
builder.Services.AddWindowsService(service => service.ServiceName = "RelaxKonOSGuardian");
builder.Services.AddSystemd();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(new GuardianControllerLease(ownership));
builder.Services.AddSingleton(new GuardianEventJournal(options.DataDirectory));
builder.Services.AddSingleton<WorkloadSupervisor>();
builder.Services.AddSingleton<ScriptTaskSupervisor>();
builder.Services.AddSingleton<GuardianPipeServer>();
builder.Services.AddSingleton<ProtectedServerMonitor>();
builder.Services.AddHostedService<GuardianWorker>();

await builder.Build().RunAsync();
