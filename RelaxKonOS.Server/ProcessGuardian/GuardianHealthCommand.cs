using Microsoft.Extensions.Configuration;

namespace RelaxKonOS.Server.ProcessGuardian;

/// <summary>Host-local deployment check; never prints configuration or IPC credentials.</summary>
public static class GuardianHealthCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var configuration = new ConfigurationBuilder();
            switch (args.Length)
            {
                case 3 when args[1] == "--host-config":
                    configuration.AddJsonFile(Path.GetFullPath(args[2]), optional: false);
                    break;
                case 3 when args[1] == "--environment-file":
                    configuration.AddInMemoryCollection(File.ReadLines(args[2])
                        .Where(line => line.StartsWith("GuardianAgent__", StringComparison.Ordinal))
                        .Select(line => line.Split('=', 2))
                        .Where(parts => parts.Length == 2)
                        .ToDictionary(parts => parts[0].Replace("__", ":"), parts => (string?)parts[1]));
                    break;
                default:
                {
                    if (args.Length != 1) return 64;
                    configuration.AddEnvironmentVariables();
                    break;
                }
            }
            // Explicit deployment inputs must not be silently replaced by the caller's environment.
            var section = configuration.Build().GetSection("GuardianAgent");
            if (!section.GetValue<bool>("Enabled") || string.IsNullOrWhiteSpace(section["PipeName"]) ||
                string.IsNullOrWhiteSpace(section["SharedSecret"])) return 70;
            var options = section.Get<GuardianAgentOptions>()!;
            var service = new NamedPipeProcessGuardianService(options);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var status = await service.GetStatusAsync(timeout.Token);
            return status is { IsInstalled: true, IsRunning: true } ? 0 : 70;
        }
        catch { return 70; }
    }
}
