using System.Net;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.AppSDK;

/// <summary>Compare the immutable identity available at this stage of a desktop installation request.</summary>
public static class InstallationReceipt
{
    public static bool Matches([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] InstallationOperationDto? value,
        InstallationServiceId? service = null,
        InstallationOperationKind? kind = null, Guid? id = null, bool activeOnly = false) =>
        value is not null && value.OperationId != Guid.Empty
        && Enum.IsDefined(value.Service) && Enum.IsDefined(value.Kind) && Enum.IsDefined(value.State)
        && (service is null || value.Service == service) && (kind is null || value.Kind == kind)
        && (id is null || value.OperationId == id)
        && (!activeOnly || value.State is InstallationOperationState.Queued or InstallationOperationState.Running);
}

/// <summary>Transport operations used by the installation task workflow.</summary>
public interface IInstallationOperations
{
    Task<InstallationOperationDto?> StartAsync(InstallationServiceId service, InstallationOperationKind kind,
        object options, string key, CancellationToken cancellationToken);
    Task<InstallationOperationDto?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<InstallationOperationDto?> GetActiveAsync(InstallationServiceId service, CancellationToken cancellationToken);
    Task<InstallationOperationDto?> CancelAsync(Guid id, CancellationToken cancellationToken);
}

public interface IDatabaseInstallationOperations : IInstallationOperations
{
    Task<bool> RequestAuthorizationAsync(InstallationServiceId service, CancellationToken cancellationToken = default);
}

public interface IInstallationPackageOperations : IInstallationOperations
{
    Task<InstallationFileReferenceDto?> CreateFileReferenceAsync(InstallationServiceId service, string path,
        CancellationToken cancellationToken);
    Task<InstallationFileReferenceDto?> UploadPackageAsync(InstallationServiceId service, string fileName,
        Stream content, CancellationToken cancellationToken);
    Task<InstallationFileReferenceDto?> DownloadAndUploadPackageAsync(InstallationServiceId service, string url,
        string fileName, CancellationToken cancellationToken);
}

public sealed class InstallationApiException(string code, HttpStatusCode status) : Exception(code)
{
    public string ProblemCode { get; } = code;
    public HttpStatusCode Status { get; } = status;
}

public sealed class InstallationAuthorizationException(string problemCode) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
}
