using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Media.Imaging;

namespace RelaxKonOS.Settings.Contracts;

public interface IAccountSecurityPage : INotifyPropertyChanged
{
    Func<string, string> Labels { get; }
    object? Status { get; }
    Bitmap? PairingQrCode { get; }
    string Alias { get; }
    string Capability { get; }
    string Method { get; }
    string OwnerDevicePairingRequirement { get; }
    string PairingCode { get; }
    string PairingServerUrl { get; set; }
    bool Busy { get; }
    bool HasAlias { get; }
    string LoginAction { get; }
    string SystemLogin { get; }
    string SystemUsername { get; }
    bool CanCreate { get; }
    bool CanCreateOwnerDevicePairing { get; }
    bool CanManage { get; }
    bool CanRestore { get; }
    bool HasPairingQrCode { get; }
    bool OwnerDevicePairingSignInRequired { get; }
    ICommand CreateOwnerDevicePairingCommand { get; }
    ICommand LoadCommand { get; }
    ICommand OperateCommand { get; }
}
