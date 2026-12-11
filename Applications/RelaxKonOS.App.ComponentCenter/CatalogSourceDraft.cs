using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ComponentCenter;

public sealed partial class CatalogSourceDraft : ObservableObject, IComponentCatalogSourceDraft
{
    [ObservableProperty] private string _sourceId = "";
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private string _publisherId = "";
    [ObservableProperty] private string _baseUri = "";
    [ObservableProperty] private string _catalogPath = "catalog.signed.json";
    [ObservableProperty] private string _keyId = "";
    [ObservableProperty] private string _publicKeySpki = "";
    [ObservableProperty] private string _maximumValiditySeconds = "2592000";
    [ObservableProperty] private bool _allowRoapp = true;
    [ObservableProperty] private bool _allowApt;
    [ObservableProperty] private bool _allowArchive;
    [ObservableProperty] private bool _allowDownload;
    [ObservableProperty] private string _privateNetwork = "";
    [ObservableProperty] private string _privatePort = "443";
}
