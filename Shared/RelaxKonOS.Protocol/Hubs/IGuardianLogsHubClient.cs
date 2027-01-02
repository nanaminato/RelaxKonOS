using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Protocol.Hubs;

/// <summary>Guardian 日志订阅者的服务器推送契约。</summary>
public interface IGuardianLogsHubClient
{
    Task OnLogAccessEnded(string workloadId);
    Task OnLogSnapshot(string workloadId, IReadOnlyList<GuardianLogEntryDto> logs);
}
