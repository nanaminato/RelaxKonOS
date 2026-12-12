using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Primitives;

namespace RelaxKonOS.App.Docker.Views;

/// <summary>Opens the Docker AXAML dialog views at their intended sizes.</summary>
public static class DockerManagerDialogs
{
    public static Task ShowCreateContainerAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.container.create"), dialog => new DockerContainerDialogView(vm, dialog, owner), new Size(720, 690));

    public static Task ShowEditContainerAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.container.edit"), dialog => new DockerContainerEditDialogView(vm, dialog, owner), new Size(520, 250));

    public static Task ShowContainerDetailsAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.container.details"), dialog => new DockerContainerDetailsDialogView(vm, dialog), new Size(720, 620));

    public static Task ShowResourceDetailsAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.ResourceDetailsTitle, dialog => new DockerResourceDetailsDialogView(vm, dialog), new Size(620, 460));

    public static Task ShowErrorDialogAsync(IExternalAppWindowHandle owner, DockerText text, string message) =>
        owner.ShowDialogAsync<bool>(text.Get("docker.read_error.title"), dialog => new DockerErrorDialogView(message, dialog, text), new Size(460, 220));

    public static Task ShowDeployStackAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        ShowStackEditorAsync(owner, vm, editing: false);

    public static Task ShowEditStackAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        ShowStackEditorAsync(owner, vm, editing: true);

    private static async Task ShowStackEditorAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm, bool editing)
    {
        if (!editing) vm.ClearStackDraft();
        try
        {
            var title = vm.Labels.Get(editing ? "docker.stack.edit" : "docker.stack.deploy_title");
            await owner.ShowDialogAsync<bool>(title, dialog => new DockerStackDialogView(vm, dialog, owner, editing), new Size(760, 620));
        }
        finally { vm.ClearStackDraft(); }
    }

    public static Task ShowPullImageAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.image.pull"), dialog => new DockerResourceDialogView(vm, dialog, owner, DockerResourceAction.PullImage), new Size(470, 230));

    public static Task ShowCreateNetworkAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.network.create"), dialog => new DockerResourceDialogView(vm, dialog, owner, DockerResourceAction.Network), new Size(470, 280));

    public static Task ShowCreateVolumeAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.volume.create"), dialog => new DockerResourceDialogView(vm, dialog, owner, DockerResourceAction.Volume), new Size(470, 280));

    public static Task ShowDockerUnavailableAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.unavailable_dialog.title"), dialog => new DockerUnavailableDialogView(vm, dialog), new Size(460, 220));

    public static Task ShowWindowsSetupGuideAsync(IExternalAppWindowHandle owner, DockerManagerViewModel vm) =>
        owner.ShowDialogAsync<bool>(vm.Labels.Get("docker.setup_guide.title"), dialog => new DockerWindowsSetupGuideDialogView(vm, dialog), new Size(640, 590));
}
