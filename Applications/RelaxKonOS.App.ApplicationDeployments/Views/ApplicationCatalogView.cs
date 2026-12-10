using RelaxKonOS.AppSDK;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ApplicationDeployments.Views;

public sealed class ApplicationCatalogView : UserControl
{
    private readonly Func<string, string> _localize;
    private const string Prefix = "application_deployments.catalog.";
    private readonly ComboBox _releasePicker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _fields = new() { Spacing = 6 };
    private readonly TextBox _name = new() { Name = "CatalogInstanceName", MaxLength = 40 };
    private readonly TextBox _port = new() { Name = "CatalogHostPort", MaxLength = 5 };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _topology = new() { Name = "CatalogTopology", TextWrapping = TextWrapping.Wrap };
    private readonly Button _preview = new() { Name = "CatalogPreviewTopology", IsVisible = false };
    private readonly Button _install = new() { Name = "CatalogInstall", IsEnabled = false };
    private readonly List<(ApplicationCatalogFieldDto Definition, TextBox Editor)> _editors = [];
    private InstallCatalogApplicationRequest? _lastRequest;
    private string? _requestKey;
    private readonly ServerDescriptorDto? _server;
    private readonly ISystemLanguage _systemLanguage;
    private int? _previewedPort;

    public ApplicationCatalogView(IServerApplicationDeployments client, IReadOnlyList<ApplicationCatalogTemplateDto> releases,
        ServerDescriptorDto? server, ModalDialog<CatalogApplicationInstallDto?> dialog, Func<string, string> localize, ISystemLanguage systemLanguage)
    {
        this._server = server;
        this._localize = localize;
        this._systemLanguage = systemLanguage;
        dialog.CanCancelAsync = () => Task.FromResult(IsEnabled);
        _releasePicker.ItemsSource = releases.Select(release => new ComboBoxItem
        {
            Content = $"{release.Purpose} · {release.Version}",
            Tag = release,
        }).ToArray();
        _releasePicker.SelectionChanged += (_, _) => SelectRelease();
        _port.TextChanged += (_, _) => ResetTopology();
        _preview.Content = Text("preview_topology");
        _preview.Click += async (_, _) =>
        {
            if (SelectedRelease is not { } release || !_preview.IsVisible || !TryPort(out var hostPort))
            {
                _error.Text = Text("invalid");
                return;
            }
            ResetTopology();
            _error.Text = "";
            IsEnabled = false;
            try
            {
                var result = await client.PreviewCatalogTopologyAsync(release.Id, release.Version, hostPort);
                if (SelectedRelease != release || !TryPort(out var currentPort) || currentPort != hostPort) return;
                if (result.TemplateId != release.Id || result.TemplateVersion != release.Version || result.HostPort != hostPort
                    || result.BindAddress != "127.0.0.1" || result.Services.Count(service => service.Id == result.WebService) != 1)
                {
                    _error.Text = Text("preview_failed");
                    return;
                }
                _topology.Text = FormatTopology(result);
                _previewedPort = hostPort;
                _install.IsEnabled = true;
            }
            catch (ApplicationDeploymentClientException failure) { _error.Text = DeploymentText.Problem(failure.ProblemCode, localize); }
            catch (Exception failure) when (failure is HttpRequestException or OperationCanceledException or JsonException)
            { _error.Text = Text("preview_failed"); }
            finally { IsEnabled = true; }
        };
        _install.Content = Text("install");
        _install.Click += async (_, _) =>
        {
            if (SelectedRelease is not { } release || !_install.IsEnabled) return;
            if (!TryPort(out var hostPort) || (RequiresTopology(release) && _previewedPort != hostPort)
                || string.IsNullOrWhiteSpace(_name.Text) || _editors.Any(entry => entry.Definition.Required && string.IsNullOrWhiteSpace(entry.Editor.Text)))
            {
                _error.Text = Text("invalid");
                return;
            }

            var request = new InstallCatalogApplicationRequest(release.Id, release.Version, _name.Text.Trim(), hostPort,
                [.. _editors.Where(entry => entry.Editor.Text is { Length: > 0 }).Select(entry => new ApplicationCatalogFieldValueDto(entry.Definition.Id, entry.Editor.Text!))],
                Confirmed: true);
            if (_lastRequest is null || (_lastRequest with { Fields = request.Fields }) != request || !_lastRequest.Fields.SequenceEqual(request.Fields))
                _requestKey = Guid.NewGuid().ToString("N");
            _lastRequest = request;
            _error.Text = "";
            IsEnabled = false;
            try { dialog.Close(await client.InstallCatalogAsync(request, _requestKey!)); }
            catch (ApplicationDeploymentClientException failure) { _error.Text = DeploymentText.Problem(failure.ProblemCode, localize); }
            catch (Exception failure) when (failure is HttpRequestException or OperationCanceledException or JsonException)
            { _error.Text = Text("submit_failed"); }
            finally { IsEnabled = true; }
        };

        var cancel = new Button { Content = localize("common.cancel") };
        cancel.Click += (_, _) => dialog.Cancel();
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(20),
                Children =
                {
                    _releasePicker, _details, new TextBlock { Text = Text("name") }, _name,
                    new TextBlock { Text = Text("port") }, _port, _fields, _preview, _topology, _error,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _install, cancel } },
                },
            },
        };
        if (releases.Count > 0) _releasePicker.SelectedIndex = 0;
        else _details.Text = Text("empty");
    }

    private ApplicationCatalogTemplateDto? SelectedRelease => (_releasePicker.SelectedItem as ComboBoxItem)?.Tag as ApplicationCatalogTemplateDto;

    private void SelectRelease()
    {
        _fields.Children.Clear();
        _editors.Clear();
        _error.Text = "";
        ResetTopology();
        if (SelectedRelease is not { } release) return;

        var canInstall = CanInstall(release, _server);
        var volumes = string.Join(", ", release.Volumes.Select(volume => volume.ContainerPath));
        _details.Text = $"{release.Description}\n{release.MaintenanceNotes}\n"
            + Format(Prefix + "impact", release.ContainerPort, volumes.Length == 0 ? "—" : volumes);
        if (!canInstall)
        {
            _error.Text = Text("unsupported");
            return;
        }

        var language = _systemLanguage.CurrentLanguage;
        foreach (var field in release.Fields)
        {
            var label = language switch
            {
                "zh-CN" => field.Labels.Chinese,
                "ja-JP" => field.Labels.Japanese,
                _ => field.Labels.English,
            };
            var editor = new TextBox { MaxLength = 4096, Text = field.DefaultValue };
            if (field.Type == "secret") editor.PasswordChar = '●';
            _fields.Children.Add(new TextBlock { Text = field.Required ? label + " *" : label });
            _fields.Children.Add(editor);
            _editors.Add((field, editor));
        }
    }

    public static bool CanInstall(ApplicationCatalogTemplateDto release, ServerDescriptorDto? server) =>
        release is { Trusted: true, Withdrawn: false, SchemaVersion: "2", Source: "built-in" }
        && server is { Platform: HostPlatformKind.Linux }
        && release.SupportedPlatforms.Contains("linux/amd64", StringComparer.Ordinal)
        && release.RequiredCapabilities.All(capability => server.Capabilities.Contains(capability, StringComparer.Ordinal))
        && release.Fields.All(field => field.Type is "text" or "secret");

    private static bool RequiresTopology(ApplicationCatalogTemplateDto release) =>
        release.RequiredCapabilities.Contains(ServerCapabilities.ApplicationDeploymentsCompose, StringComparer.Ordinal);

    private void ResetTopology()
    {
        _topology.Text = "";
        _previewedPort = null;
        var release = SelectedRelease;
        var canInstall = release is not null && CanInstall(release, _server);
        _preview.IsVisible = canInstall && RequiresTopology(release!);
        _install.IsEnabled = canInstall && !_preview.IsVisible;
    }

    private bool TryPort(out int hostPort) =>
        int.TryParse(_port.Text, NumberStyles.None, CultureInfo.InvariantCulture, out hostPort) && hostPort is >= 1 and <= 65535;

    private string FormatTopology(CatalogApplicationTopologyDto value)
    {
        var lines = new List<string> { Format(Prefix + "topology_publish", value.BindAddress, value.HostPort, value.WebService) };
        lines.AddRange(value.Services.Select(service => Format(Prefix + "topology_service",
            service.Id, service.ContainerPort, Join(service.DependsOn), Join(service.Volumes.Select(volume => volume.ContainerPath)))));
        return string.Join("\n", lines);

        static string Join(IEnumerable<string> values) => string.Join(", ", values.DefaultIfEmpty("—"));
    }

    private string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, _localize(key), arguments);

    private string Text(string key) => _localize(Prefix + key);
}
