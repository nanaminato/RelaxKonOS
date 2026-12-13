using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.VirtualSystemDrive;
using RelaxKonOS.Protocol.Common;
using VirtualDrive = RelaxKonOS.Client.Services.VirtualSystemDrive.VirtualSystemDrive;

namespace RelaxKonOS.Client.Services.Developer;

// Fingerprints detect changes between observations. They are not a publisher's attestation.
internal sealed record PackageCandidate(DeveloperAppRecord Record, string PointerHash, string EntryHash);
internal sealed record PackageScanIssue(string? AppId, string Code, bool Retryable);
internal sealed record PackageScanResult(long Generation, ObservationSummary Summary,
    IReadOnlyList<PackageCandidate> Candidates, IReadOnlyList<PackageScanIssue> Issues);

internal interface IPackageCapabilityLifetime
{
    CancellationToken Capabilities { get; }
    string PermissionSubject { get; }
}

internal interface IInstalledPackageScanner
{
    Task<PackageScanResult> ScanAsync(CancellationToken cancellationToken);
}

public sealed partial class DeveloperPackageManager
{
    private long _scanGeneration;
    internal IInstalledPackageScanner Scanner => new InstalledPackageScanner(this);

    private sealed class InstalledPackageScanner(DeveloperPackageManager owner) : IInstalledPackageScanner
    {
        public async Task<PackageScanResult> ScanAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var generation = Interlocked.Increment(ref owner._scanGeneration);
            var candidates = new List<PackageCandidate>();
            var issues = new List<PackageScanIssue>();
            PackageScanResult Result(bool available)
            {
                cancellationToken.ThrowIfCancellationRequested();
                const string source = "desktop.external";
                var summary = ObservationSummary.Create(DateTimeOffset.UtcNow,
                    [new ObservationSource(source, available ? ObservationSourceStatus.Succeeded : ObservationSourceStatus.Failed,
                        issues.Select(issue => new ObservationIssue(source, issue.Code, issue.Retryable)).ToArray())]);
                return new(generation, summary, candidates.AsReadOnly(), issues.AsReadOnly());
            }

            string[] directories;
            try
            {
                // Resolve from the host root on every scan, including after a directory replacement.
                var root = owner._drive.ExternalProgramsDirectory;
                directories = Directory.GetDirectories(root);
                Array.Sort(directories, StringComparer.Ordinal);
            }
            catch (Exception error) when (IsReadError(error))
            {
                issues.Add(new(null, error is DirectoryNotFoundException ? "vsd.package.root.missing" : "vsd.package.root.unreadable", true));
                return Result(false);
            }

            foreach (var directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = Path.GetFileName(directory);
                if (id == ".staging") continue;
                if (!ApplicationDescriptorValidator.IsValidAppId(id))
                {
                    issues.Add(new(null, VirtualSystemDriveProblemCode.AppIdInvalid, false));
                    continue;
                }
                try
                {
                    candidates.Add(await owner.ReadCandidateAsync(id, cancellationToken));
                }
                catch (Exception error) when (IsReadError(error))
                {
                    issues.Add(new(id, error is VirtualSystemDriveException vsd ? vsd.ProblemCode
                        : VirtualSystemDriveProblemCode.PackageLayoutInvalid, error is IOException or UnauthorizedAccessException
                            or VirtualSystemDriveException { ProblemCode: EvidenceUnavailable }));
                }
            }
            return Result(true);
        }

        private static bool IsReadError(Exception error) => error is IOException or UnauthorizedAccessException
            or BadImageFormatException or InvalidOperationException or InvalidDataException or ArgumentException or JsonException or NotSupportedException;
    }

    private async Task<PackageCandidate> ReadCandidateAsync(string id, CancellationToken ct)
    {
        var pointerHash = await FingerprintAsync(CurrentPath(id), VirtualDrive.MaximumJsonBytes, ct);
        var current = await ReadPointerAsync(id, ct);
        var record = await ReadVersionAsync(id, current.VersionId, ct);
        var entryPath = _drive.ResolveUnder(record.Path, record.EntryAssembly);
        await using var assembly = File.OpenRead(entryPath);
        using var pe = new PEReader(assembly, PEStreamOptions.LeaveOpen);
        if (!pe.HasMetadata || !pe.GetMetadataReader().IsAssembly)
            throw new VirtualSystemDriveException(VirtualSystemDriveProblemCode.PackageLayoutInvalid);
        assembly.Position = 0;
        var entryHash = Convert.ToHexString(await SHA256.HashDataAsync(assembly, ct));
        if (pointerHash != await FingerprintAsync(CurrentPath(id), VirtualDrive.MaximumJsonBytes, ct))
            throw new VirtualSystemDriveException("vsd.package.pointer.changed");
        return new(record, pointerHash, entryHash);
    }

    private static async Task<string> FingerprintAsync(string path, long limit, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length == 0 || input.Length > limit)
            throw new VirtualSystemDriveException(VirtualSystemDriveProblemCode.PackageLayoutInvalid);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
    }
}
