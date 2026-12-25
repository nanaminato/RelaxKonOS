using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Installations;

namespace RelaxKonOS.Server.Startup;

// Only the explicit local uninstall command may select destructive work. Settings files
// and environment variables cannot request cleanup, replace its data root or add components.
internal sealed record ComponentRemovalCommand(string DataRoot, string Components, bool InspectOnly)
{
    internal static bool TryParse(string[] args, out ComponentRemovalCommand? command)
    {
        command = null;
        if (!args.Any(arg => arg.StartsWith("--maintenance", StringComparison.OrdinalIgnoreCase))) return true;
        if (args is not ["--contentRoot", var content, var action,
                         "--maintenanceDataRoot", var data, "--maintenanceComponents", var components] ||
            action is not ("--maintenance=check-component-state" or "--maintenance=remove-managed-components") ||
            !Path.IsPathFullyQualified(content) || !Path.IsPathFullyQualified(data) ||
            !ManagedComponentCleanup.ValidSelection(components)) return false;
        command = new(data, components, action == "--maintenance=check-component-state");
        return true;
    }
}

internal static class MaintenanceStartup
{
    public static async Task RunMaintenanceAsync(this WebApplication app, WebApplicationBuilder builder,
        ServerModeResolver serverModeResolver, ComponentRemovalCommand command)
    {
        await using var lifetime = app;
        if (command.InspectOnly) throw new InvalidOperationException("A read-only check cannot dispatch cleanup.");
        var personalCleanup = serverModeResolver.Mode == RelaxKonOS.Protocol.Common.ServerMode.User;
        var personalOwner = personalCleanup && OperatingSystem.IsWindows()
            && builder.Configuration["Personal:OwnerSid"] == System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        if (!ManagedComponentCleanup.IsAuthorized() && !personalOwner)
            throw new UnauthorizedAccessException("Managed component cleanup requires local administrator/root authority.");
        if (personalCleanup && !OperatingSystem.IsWindows())
            throw new InvalidOperationException("Linux User Mode does not own system components.");
        var receiptPath = Path.Combine(command.DataRoot, "server", "deployment", "component-cleanup.json");
        var receipt = await ManagedComponentCleanup.RemoveAsync(app.Services, receiptPath, command.DataRoot,
            personalCleanup, CancellationToken.None, command.Components);
        if (receipt.Succeeded) Console.WriteLine(receipt.Confirmation());
        Environment.ExitCode = receipt.Succeeded ? 0 : 70;
    }
}
