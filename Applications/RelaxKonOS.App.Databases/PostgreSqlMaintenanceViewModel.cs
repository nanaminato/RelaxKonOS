using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;
namespace RelaxKonOS.App.Databases;
public sealed partial class PostgreSqlMaintenanceViewModel(IServerPostgreSql client, InstallationTaskViewModel installation):ObservableObject,IDisposable
{
    public InstallationTaskViewModel Installation=>installation;
    public InstallationTaskViewModel? ScheduleInstallation {get;set;}
    public Func<PostgreSqlMaintenanceCommand, Task<bool>>? ConfirmScheduleAsync {get;set;}
    private PostgreSqlInstallationRequest? _policyPending;
    [ObservableProperty] private bool _scheduleEnabled;
    [ObservableProperty] private int _intervalHours=24;
    [ObservableProperty] private int _keepLast=3;
    [ObservableProperty] private bool _allowDowntime;
    public string NextDue=>Snapshot?.BackupSchedule is {Enabled:true} policy?policy.NextDueAt.ToLocalTime().ToString("g"):"—";
    public DatabaseStatus ScheduleOutcome=>DatabaseStatus.Key(Snapshot?.BackupSchedule?.LastOutcome??"database.backup_schedule_no_run");
    public DatabaseStatus ScheduledTask => Snapshot?.ScheduledOperation is { } operation
        ? DatabaseStatus.Key("database.installation_stage." + operation.Stage, operation.OperationId + " · ")
        : DatabaseStatus.Literal("—");
    public bool CanConfigureSchedule=> (Snapshot?.Instances?.FirstOrDefault()?.Id == Snapshot?.InstanceId || Snapshot?.Instances is null)&&!_invalid&&!Busy&&CanManage&&!installation.IsActive&&ScheduleInstallation is {IsActive:false}&&OtherBusy?.Invoke()!=true&&!HasPending
        &&Snapshot is {Supported:true,Managed:true,InstanceId:not null,PendingOperationId:null};
    public bool CanRecoverSchedule=>!_invalid&&!Busy&&CanManage&&!installation.IsActive&&ScheduleInstallation is {IsActive:false}&&OtherBusy?.Invoke()!=true&&!HasPending
        &&Snapshot?.PendingMaintenance?.Action is PostgreSqlMaintenanceAction.ConfigureBackupSchedule or PostgreSqlMaintenanceAction.ScheduledBackup;
    public bool CanResumeSchedule=>!_invalid&&!Busy&&CanManage&&ScheduleInstallation is {IsActive:false}&&_policyPending is not null;
    public bool CanDeleteBackup=>Ready&&SelectedBackup is not null;

    public Func<PostgreSqlMaintenanceCommand?,Task<bool>>? ConfirmAsync {get;set;}
    public Func<bool>? OtherBusy {get;set;}
    public bool CanManage {get;set;}
    private bool _invalid;
    private bool _migrationPlan;
    [ObservableProperty] private bool _migrationSourceAccepted;
    private bool SharedPackageWritable => Snapshot?.Instances?.Count is not > 1;
    public bool ShowsMigration => Snapshot?.Version == "16.15-0ubuntu0.24.04.1";
    public bool CanPlanMigration => ShowsMigration && SharedPackageWritable && CanBackup;
    public bool CanPlanMaintenance => SharedPackageWritable && Ready;
    public bool CanMigrate=>CanPlanMigration&&HasPlan&&_migrationPlan&&MigrationSourceAccepted&&Plan is {ProblemCode:null,Candidate.PackageName:"postgresql-18"};
    public string PlanDetails=>Plan?.Candidate is {} target?target.BaseUri+" · "+target.Suite+"\n"+string.Join("\n",target.AlsoInstalls.Select(x=>Uri.UnescapeDataString(x.FileName))):"";
    partial void OnMigrationSourceAcceptedChanged(bool value)=>Notify();
    private PostgreSqlInstallationRequest? _pending;
    [ObservableProperty] private PostgreSqlState? _snapshot;
    [ObservableProperty] private PostgreSqlState? _plan;
    [ObservableProperty] private PostgreSqlBackup? _selectedBackup;
    [ObservableProperty] private string _deleteConfirmation="";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private DatabaseStatus _notice=DatabaseStatus.Literal("");
    public bool HasPending=>_pending is not null||_policyPending is not null;
    public IEnumerable<PostgreSqlBackup> Backups=>Snapshot?.Backups??[];
    public string Candidate=>Plan?.Candidate?.Version??"—";
    private bool Ready=>!_invalid&&!Busy&&CanManage&&!installation.IsActive&&ScheduleInstallation?.IsActive!=true&&OtherBusy?.Invoke()!=true&&!HasPending&&Snapshot is {Supported:true,Managed:true,InstanceId:not null,PendingOperationId:null,RemoteAccess:null};
    public bool CanBackup=>Ready&&Snapshot is {Installed:true,ProblemCode:null};
    public bool CanRestore=>CanBackup&&SelectedBackup is {RestoreVerified:true} b&&b.Version==Snapshot!.Version;
    private bool HasPlan => Plan is { Candidate: not null } target && Snapshot is { } observed
        && target.InstanceId == observed.InstanceId && target.Revision == observed.Revision;
    public bool CanUpdate=>SharedPackageWritable&&CanBackup&&HasPlan&&!_migrationPlan&&Plan!.ProblemCode is null&&Plan.Candidate!.Version!=Snapshot!.Version;
    public bool CanRepair=>SharedPackageWritable&&Ready&&Snapshot?.Installed==true&&HasPlan&&!_migrationPlan&&Plan!.Candidate!.Version==Snapshot.Version;
    public bool CanReinstall=>SharedPackageWritable&&Ready&&Snapshot?.PackageRemoved==true&&HasPlan&&!_migrationPlan;
    public bool CanKeepData=>SharedPackageWritable&&CanBackup;
    public bool CanDeleteInstance => CanBackup && Snapshot?.Instances is { Count: > 1 } instances
        && Snapshot.InstanceId is { } id && instances[0].Id != id && DeleteConfirmation == id.ToString("N");
    public bool CanDelete=>SharedPackageWritable&&CanBackup&&DeleteConfirmation==Snapshot!.InstanceId!.Value.ToString("N");
    public bool CanRecover=>!_invalid&&!Busy&&CanManage&&!installation.IsActive&&ScheduleInstallation?.IsActive!=true&&OtherBusy?.Invoke()!=true&&!HasPending&&Snapshot?.PendingMaintenance is {Action:not (PostgreSqlMaintenanceAction.ConfigureBackupSchedule or PostgreSqlMaintenanceAction.ScheduledBackup)};
    public bool CanResume=>!_invalid&&!Busy&&CanManage&&!installation.IsActive&&_pending is not null;
    partial void OnSnapshotChanged(PostgreSqlState? value)
    {
        _migrationPlan=false;MigrationSourceAccepted=false;Plan=null;var policy=value?.BackupSchedule;ScheduleEnabled=policy?.Enabled??false;IntervalHours=policy?.IntervalHours??24;KeepLast=policy?.KeepLast??3;AllowDowntime=policy?.AllowDowntime??false;Notify();
    }
    partial void OnPlanChanged(PostgreSqlState? value)=>Notify();
    partial void OnBusyChanged(bool value)=>Notify();
    partial void OnDeleteConfirmationChanged(string value)=>Notify();
    partial void OnSelectedBackupChanged(PostgreSqlBackup? value)=>Notify();
    public void Notify(){foreach(var name in new[]{nameof(ShowsMigration),nameof(CanPlanMigration),nameof(CanPlanMaintenance),nameof(CanMigrate),nameof(CanKeepData),nameof(PlanDetails),nameof(CanConfigureSchedule),nameof(CanRecoverSchedule),nameof(CanResumeSchedule),nameof(CanDeleteBackup),nameof(NextDue),nameof(ScheduleOutcome),nameof(ScheduledTask),nameof(HasPending),nameof(Backups),nameof(Candidate),nameof(CanBackup),nameof(CanRestore),nameof(CanUpdate),nameof(CanRepair),nameof(CanReinstall),nameof(CanDelete),nameof(CanDeleteInstance),nameof(CanRecover),nameof(CanResume)})OnPropertyChanged(name);}
    [RelayCommand] private Task PlanAsync() => CanPlanMaintenance ? ReadPlanAsync(migration: false) : Task.CompletedTask;
    [RelayCommand] private Task MigrationPlanAsync() => CanPlanMigration ? ReadPlanAsync(migration: true) : Task.CompletedTask;

    private async Task ReadPlanAsync(bool migration)
    {
        var before = Snapshot!;
        Busy = true;
        _migrationPlan = false;
        MigrationSourceAccepted = false;
        Plan = null;
        try
        {
            var result = migration ? await client.MigrationPlanAsync(default) : await client.MaintenancePlanAsync(default);
            if (_invalid || Snapshot is not { } current || current.InstanceId != before.InstanceId
                || current.Revision != before.Revision) return;
            if (result.InstanceId != before.InstanceId || result.Revision != before.Revision)
            {
                Notice = DatabaseStatus.Key("database.maintenance_plan_failed");
                return;
            }
            if (result.Candidate is null)
            {
                Notice = DatabaseStatus.Key(result.ProblemCode ?? "database.maintenance_plan_failed");
                return;
            }
            _migrationPlan = migration;
            Plan = result;
            Notice = result.ProblemCode is { } problem ? DatabaseStatus.Key(problem) : DatabaseStatus.Literal("");
        }
        catch (InstallationApiException error) { Notice = DatabaseStatus.Key(error.ProblemCode); }
        catch { Notice = DatabaseStatus.Key("database.maintenance_plan_failed"); }
        finally { Busy = false; }
    }
    [RelayCommand] private Task MigrateAsync()=>Submit(PostgreSqlMaintenanceAction.MigrateMajor,CanMigrate);
    [RelayCommand] private async Task SaveScheduleAsync()
    {
        if(!CanConfigureSchedule)return;
        var policy=new PostgreSqlBackupScheduleRequest(ScheduleEnabled,IntervalHours,KeepLast,AllowDowntime);
        if(IntervalHours is <1 or >168||KeepLast is <1 or >6){Notice=DatabaseStatus.Key("database.backup_schedule_invalid");return;}
        var before=Snapshot!;Busy=true;
        try
        {
            var command = new PostgreSqlMaintenanceCommand(PostgreSqlMaintenanceAction.ConfigureBackupSchedule,
                before.InstanceId!.Value, before.Revision, Schedule: policy);
            if (ConfirmScheduleAsync is null || !await ConfirmScheduleAsync(command) || _invalid) return;
            _policyPending = new PostgreSqlInstallationRequest(true, Maintenance: command);
            await SendPolicy();
        }
        finally{Busy=false;}
    }
    [RelayCommand] private async Task RecoverScheduleAsync()
    {
        if(!CanRecoverSchedule)return;var original=Snapshot!.PendingOperationId;Busy=true;
        try{if(ConfirmAsync is null||!await ConfirmAsync(null)||_invalid)return;_policyPending=new PostgreSqlInstallationRequest(true,RecoverOperationId:original);await SendPolicy();}finally{Busy=false;}
    }
    [RelayCommand] private async Task ResumeScheduleAsync(){if(!CanResumeSchedule)return;Busy=true;try{await SendPolicy();}finally{Busy=false;}}
    private async Task SendPolicy()
    {
        var task=ScheduleInstallation!;var previous=task.Operation?.OperationId;
        await task.SubmitAsync(_policyPending!.RecoverOperationId is null?InstallationOperationKind.Configure:InstallationOperationKind.Repair,_policyPending);
        if(!task.HasPendingSubmission||task.Operation?.OperationId is {} accepted&&accepted!=previous)_policyPending=null;Notify();
    }
    [RelayCommand] private Task DeleteBackupAsync()=>Submit(PostgreSqlMaintenanceAction.DeleteBackup,CanDeleteBackup);
    [RelayCommand] private Task UpdateAsync()=>Submit(PostgreSqlMaintenanceAction.Update,CanUpdate);
    [RelayCommand] private Task RepairAsync()=>Submit(PostgreSqlMaintenanceAction.Repair,CanRepair);
    [RelayCommand] private Task BackupAsync()=>Submit(PostgreSqlMaintenanceAction.Backup,CanBackup);
    [RelayCommand] private Task RestoreAsync()=>Submit(PostgreSqlMaintenanceAction.Restore,CanRestore);
    [RelayCommand] private Task ReinstallAsync()=>Submit(PostgreSqlMaintenanceAction.Reinstall,CanReinstall);
    [RelayCommand] private Task KeepDataAsync()=>Submit(PostgreSqlMaintenanceAction.UninstallKeepData,CanKeepData);
    [RelayCommand] private Task DeleteInstanceAsync()=>Submit(PostgreSqlMaintenanceAction.DeleteInstance,CanDeleteInstance);
    [RelayCommand] private Task DeleteDataAsync()=>Submit(PostgreSqlMaintenanceAction.UninstallDeleteData,CanDelete);
    private async Task Submit(PostgreSqlMaintenanceAction action,bool allowed)
    {
        if(!allowed)return;
        var command=new PostgreSqlMaintenanceCommand(action,Snapshot!.InstanceId!.Value,Snapshot.Revision,
            action is PostgreSqlMaintenanceAction.Update or PostgreSqlMaintenanceAction.Repair or PostgreSqlMaintenanceAction.Reinstall or PostgreSqlMaintenanceAction.MigrateMajor?Plan!.Candidate:null,
            action is PostgreSqlMaintenanceAction.Restore or PostgreSqlMaintenanceAction.DeleteBackup?SelectedBackup!.Id:null,
            action is PostgreSqlMaintenanceAction.UninstallDeleteData or PostgreSqlMaintenanceAction.DeleteInstance?DeleteConfirmation:null,
            MigrationSourceFingerprint:action==PostgreSqlMaintenanceAction.MigrateMajor?"B97B0AFCAA1A47F044F244A07FCC7D46ACCC4CF8":null);
        Busy=true;
        try{if(ConfirmAsync is null||!await ConfirmAsync(command)||_invalid)return;_pending=new PostgreSqlInstallationRequest(true,Maintenance:command);await Send();}finally{Busy=false;}
    }
    [RelayCommand] private async Task RecoverAsync()
    {
        if(!CanRecover)return;var original=Snapshot!.PendingOperationId;Busy=true;
        try{if(ConfirmAsync is null||!await ConfirmAsync(null)||_invalid)return;_pending=new PostgreSqlInstallationRequest(true,RecoverOperationId:original);await Send();}finally{Busy=false;}
    }
    [RelayCommand] private async Task ResumeAsync(){if(!CanResume)return;Busy=true;try{await Send();}finally{Busy=false;}}
    private async Task Send()
    {
        var previous=installation.Operation?.OperationId;
        await installation.SubmitAsync(_pending!.RecoverOperationId is null?InstallationOperationKind.Configure:InstallationOperationKind.Repair,_pending);
        if(!installation.HasPendingSubmission||installation.Operation?.OperationId is {} accepted&&accepted!=previous)_pending=null;
        Notify();
    }
    public void Invalidate(){_invalid=true;Snapshot=null;_pending=null;_policyPending=null;Notify();}
    public void Dispose(){Invalidate();installation.Dispose();ScheduleInstallation?.Dispose();}
}
