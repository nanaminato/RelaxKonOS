using System.ComponentModel;

namespace RelaxKonOS.AppSDK;

/// <summary>Editable values displayed by the package before the host constructs a reviewed policy.</summary>
public interface IComponentCatalogSourceDraft : INotifyPropertyChanged
{
    string SourceId { get; set; }
    string DisplayName { get; set; }
    string PublisherId { get; set; }
    string BaseUri { get; set; }
    string CatalogPath { get; set; }
    string KeyId { get; set; }
    string PublicKeySpki { get; set; }
    string MaximumValiditySeconds { get; set; }
    bool AllowRoapp { get; set; }
    bool AllowApt { get; set; }
    bool AllowArchive { get; set; }
    bool AllowDownload { get; set; }
    string PrivateNetwork { get; set; }
    string PrivatePort { get; set; }
}
