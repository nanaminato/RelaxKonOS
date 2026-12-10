using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Installations;
namespace RelaxKonOS.App.Databases;
public sealed partial class PostgreSqlRemoteViewModel(IServerCertificates certificates, InstallationTaskViewModel installation) : ObservableObject, IDisposable
{
    public InstallationTaskViewModel Installation => installation;
    public Func<Task<bool>>? ConfirmAsync { get; set; }
    public Func<bool>? OtherBusy { get; set; }
    public bool CanManage { get; set; }
    private bool _invalid;
    private PostgreSqlInstallationRequest? _pending;
    [ObservableProperty] private PostgreSqlState? _snapshot;
    [ObservableProperty] private string _listenAddress="";
    [ObservableProperty] private string _serverName="";
    [ObservableProperty] private string _sources="";
    [ObservableProperty] private PostgreSqlAccount? _selectedAccount;
    [ObservableProperty] private CertificateDto? _selectedCertificate;
    [ObservableProperty] private IReadOnlyList<CertificateDto> _choices=[];
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private DatabaseStatus _notice=DatabaseStatus.Literal("");
    public IEnumerable<PostgreSqlAccount> Accounts => Snapshot?.Accounts?.Where(x=>x.Permission!=PostgreSqlPermission.Migration)??[];
    public bool HasPending => _pending is not null;
    private bool Ready => !_invalid && !Busy && CanManage && !installation.IsActive && OtherBusy?.Invoke()!=true && _pending is null && Snapshot is { Supported:true, Installed:true, InstanceId:not null };
    public bool CanEnable => (Snapshot?.Instances?.FirstOrDefault()?.Id == Snapshot?.InstanceId || Snapshot?.Instances is null) && Ready && Snapshot is { RemoteAccess:null, PendingOperationId:null, ConnectionVerified:true };
    public bool CanClose => Ready && Snapshot is { RemoteAccess:not null, PendingOperationId:null };
    public bool CanRecover => Ready && Snapshot?.PendingRemoteAccess is not null;
    public bool CanResume => !_invalid && !Busy && CanManage && !installation.IsActive && _pending is not null;
    public string ConnectionInfo => Snapshot?.RemoteAccess is {} r ? $"host={r.ServerName} port={Snapshot.Port} dbname={r.Database} user={r.Account} sslmode=verify-full" : "";
    partial void OnSnapshotChanged(PostgreSqlState? value) { OnPropertyChanged(nameof(Accounts));Notify(); }
    partial void OnBusyChanged(bool value)=>Notify();
    public void Notify(){foreach(var n in new[]{nameof(CanEnable),nameof(CanClose),nameof(CanRecover),nameof(CanResume),nameof(HasPending),nameof(ConnectionInfo)})OnPropertyChanged(n);}
    [RelayCommand] public async Task RefreshCertificatesAsync()
    {
        try { Choices=(await certificates.ListAsync()).Where(x=>x.Status is CertificateStatus.Active or CertificateStatus.Issued && x.FingerprintSha256 is not null).ToArray(); }
        catch { Notice=DatabaseStatus.Key("database.tls_invalid"); }
    }
    [RelayCommand] private Task EnableAsync()=>SubmitAsync(true);
    [RelayCommand] private Task CloseAsync()=>SubmitAsync(false);
    private async Task SubmitAsync(bool enabled)
    {
        if(!(enabled?CanEnable:CanClose))return;
        var command=enabled ? new PostgreSqlRemoteCommand(Snapshot!.InstanceId!.Value,Snapshot.Revision,true,ListenAddress.Trim(),ServerName.Trim(),SelectedAccount?.Database,SelectedAccount?.Name,
            Sources.Split([',',';','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),SelectedCertificate?.Id,SelectedCertificate?.FingerprintSha256)
            :new PostgreSqlRemoteCommand(Snapshot!.InstanceId!.Value,Snapshot.Revision,false);
        if(!PostgreSqlRemoteValidation.Valid(command)){Notice=DatabaseStatus.Key("database.remote_request_invalid");return;}
        Busy=true;
        try { if(ConfirmAsync is null || !await ConfirmAsync() || _invalid)return;_pending=new PostgreSqlInstallationRequest(true,RemoteAccess:command);await Send(); }
        finally { Busy=false; }
    }
    [RelayCommand] private async Task RecoverAsync()
    {
        if(!CanRecover)return;Busy=true;
        try { if(ConfirmAsync is null || !await ConfirmAsync() || _invalid)return;_pending=new PostgreSqlInstallationRequest(true,RecoverOperationId:Snapshot!.PendingOperationId);await Send(); }
        finally { Busy=false; }
    }
    [RelayCommand] private async Task ResumeAsync(){if(!CanResume)return;Busy=true;try{await Send();}finally{Busy=false;}}
    private async Task Send()
    {
        var previous=installation.Operation?.OperationId;
        await installation.SubmitAsync(_pending!.RecoverOperationId is null?InstallationOperationKind.Configure:InstallationOperationKind.Repair,_pending);
        if(!installation.HasPendingSubmission || installation.Operation?.OperationId is {} accepted && accepted!=previous)_pending=null;
        Notify();
    }
    public void Invalidate(){_invalid=true;Snapshot=null;_pending=null;Notify();}
    public void Dispose(){Invalidate();installation.Dispose();}
}
