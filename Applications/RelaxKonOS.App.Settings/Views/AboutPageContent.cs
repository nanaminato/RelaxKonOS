using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public sealed partial class AboutPageContent(Func<string, string> localize) : ObservableObject, ISettingsAboutContent
{
    private IReadOnlyList<AboutLink>? _links;
    public IReadOnlyList<AboutLink> Links => _links ??=
    [
        new(this, "website", new Uri("https://relaxkonos.com/")),
        new(this, "all_products", new Uri("https://relaxkon.com/")),
        new(this, "source", new Uri("https://github.com/nanaminato/RelaxKonOS"))
    ];

    public Func<string, string> Labels => localize;

    public void RefreshLanguage()
    {
        OnPropertyChanged(string.Empty);
        foreach (var link in Links) link.RefreshLanguage();
    }

    public string ProductName => "RelaxKonOS";
    public string AppVersion => "0.1";
    public string LicenseName => "RelaxKonOS Non-Commercial Source-Available License";
    public string Copyright => "Copyright © 2026 RelaxKonOS. All rights reserved.";
    public LegalTextDocument ProjectLicense { get; } = new("settings.about_page.license", "Assets/Legal/LICENSE.txt");
    public LegalTextDocument ThirdPartyNotices { get; } = new("settings.about_page.third_party", "Assets/Legal/THIRD_PARTY_NOTICES.md");

    public Func<Uri, Task>? RequestOpenUriAsync { get; set; }
    public Func<string, Task>? RequestCopyTextAsync { get; set; }
    public Func<LegalTextDocument, Task>? RequestLegalDocumentAsync { get; set; }

    [RelayCommand] private Task ViewProjectLicenseAsync() => RequestLegalDocumentAsync?.Invoke(ProjectLicense) ?? Task.CompletedTask;
    [RelayCommand] private Task ViewThirdPartyNoticesAsync() => RequestLegalDocumentAsync?.Invoke(ThirdPartyNotices) ?? Task.CompletedTask;
}

public sealed partial class AboutLink(AboutPageContent owner, string name, Uri uri) : ObservableObject
{
    private string? _statusKey;
    public string Name => owner.Labels("settings.about_page." + name);
    public string Address => uri.AbsoluteUri;
    public string CopyLabel => owner.Labels("settings.about_page.copy_link");
    public string OpenLabel => owner.Labels("settings.about_page.open_link");
    public string OpenName => $"{OpenLabel} · {Name}";
    public string CopyName => $"{CopyLabel} · {Name}";
    public string Status => _statusKey is null ? "" : owner.Labels("settings.about_page." + _statusKey);
    internal void RefreshLanguage() => OnPropertyChanged(string.Empty);

    [RelayCommand] private Task CopyAsync() => RunAsync(() => owner.RequestCopyTextAsync?.Invoke(Address), true);
    [RelayCommand] private Task OpenAsync() => RunAsync(() => owner.RequestOpenUriAsync?.Invoke(uri), false);

    private long _operation;
    private async Task RunAsync(Func<Task?> action, bool copy)
    {
        var operation = ++_operation;
        _statusKey = null;
        OnPropertyChanged(nameof(Status));
        string? result;
        try
        {
            await (action() ?? throw new InvalidOperationException());
            result = copy ? "copied" : null;
        }
        catch (Exception)
        {
            result = copy ? "copy_failed" : "open_failed";
        }
        if (operation != _operation) return;
        _statusKey = result;
        OnPropertyChanged(nameof(Status));
    }
}
