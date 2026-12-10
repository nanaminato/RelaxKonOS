using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.VirtualSystemDrive;
using RelaxKonOS.Runtime;

namespace RelaxKonOS.Client.Services.VirtualSystemDrive;

/// <summary>Single Host router for shortcut targets; ViewModels never interpret target strings.</summary>
public sealed class ShortcutActivationRouter
{
    private readonly ApplicationManager _applications;
    private readonly IAppActivationService _activations;
    private readonly IAutomationRunner _automation;

    public ShortcutActivationRouter(ApplicationManager applications, IAppActivationService activations, IAutomationRunner automation)
    {
        _applications = applications;
        _activations = activations;
        _automation = automation;
    }

    public async Task<ShortcutActivationResult> ActivateAsync(RelaxKonOsShortcut shortcut, CancellationToken cancellationToken = default)
    {
        if (!RelaxKonOsShortcutValidator.Validate(shortcut).IsValid)
            return new ShortcutActivationResult(false, VirtualSystemDriveProblemCode.ShortcutInvalid);
        return shortcut.Kind switch
        {
            RelaxKonOsShortcutKind.Application => Result(_applications.Launch(new AppId(shortcut.Target)), "vsd.shortcut.app-unavailable"),
            RelaxKonOsShortcutKind.Uri => Result(_activations.Activate(new AppActivationRequest(new Uri(shortcut.Target))).IsAccepted, "vsd.shortcut.uri-unavailable"),
            RelaxKonOsShortcutKind.RemoteFile or RelaxKonOsShortcutKind.RemoteFolder => ActivateRemotePath(shortcut.Target),
            RelaxKonOsShortcutKind.Script => await ActivateScriptAsync(shortcut.Target, cancellationToken),
            _ => new ShortcutActivationResult(false, VirtualSystemDriveProblemCode.ShortcutInvalid),
        };
    }

    private ShortcutActivationResult ActivateRemotePath(string path) =>
        Result(_activations.Activate(new AppActivationRequest(RelaxKonOsActivationUris.ExplorerPath(path))).IsAccepted, "vsd.shortcut.remote-target-unavailable");

    private static ShortcutActivationResult Result(bool succeeded, string failureCode) =>
        new(succeeded, succeeded ? "vsd.shortcut.completed" : failureCode);

    private async Task<ShortcutActivationResult> ActivateScriptAsync(string target, CancellationToken cancellationToken)
    {
        var result = await _automation.RunAsync(target, AutomationInvocationSource.UserShortcut, cancellationToken);
        return new ShortcutActivationResult(result.Succeeded, result.ProblemCode);
    }
}

public sealed record ShortcutActivationResult(bool Succeeded, string ProblemCode);
