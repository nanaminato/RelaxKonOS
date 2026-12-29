using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.ProxyServer;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class SingBoxOperations
{
    // Fixed installations have no active archive revision. Keep only the last attempt under
    // the same instance lock as apply, recovery, service actions and runtime removal.
    private static string Journal => Path.Combine(Root, "publication.json");

    internal sealed record FixedPublication(
        [property: JsonRequired] Guid OperationId,
        [property: JsonRequired] string CandidateHash,
        [property: JsonRequired] string? PreviousHash,
        [property: JsonRequired] string? PreviousFileHash,
        [property: JsonRequired] bool WasRunning,
        [property: JsonRequired, JsonConverter(typeof(JsonStringEnumConverter<ProxyServerPublicationOutcome>))] ProxyServerPublicationOutcome Outcome)
    {
        public ProxyServerPublicationReceipt Receipt() => new(OperationId, CandidateHash, PreviousHash, Outcome);

        public void Validate()
        {
            static bool Digest(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitUpper);
            if (OperationId == Guid.Empty || !Digest(CandidateHash) || !Enum.IsDefined(Outcome)
                || PreviousFileHash != null && !Digest(PreviousFileHash)
                || PreviousHash != null && PreviousHash != PreviousFileHash || WasRunning && PreviousHash == null)
                throw new InvalidDataException("Invalid fixed publication.");
        }

        public bool Matches(Guid? operationId, ProxyServerStatus status, string? fileHash)
        {
            var committed = Outcome == ProxyServerPublicationOutcome.Committed;
            return OperationId == operationId && Outcome != ProxyServerPublicationOutcome.InFlight
                && status.Installed && !status.RecoveryRequired && status.ProblemCode == null
                && status.ConfigurationHash == (committed ? CandidateHash : PreviousHash)
                && fileHash == (committed ? CandidateHash : PreviousFileHash);
        }

        public bool CanRestore(string? current, string? previous, string? published) =>
            Outcome == ProxyServerPublicationOutcome.InFlight && previous == PreviousFileHash
            && (current == PreviousFileHash || current == CandidateHash)
            && (published == PreviousHash || published == CandidateHash);
    }

    internal static FixedPublication? ReadPublication(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > 4096) throw new InvalidDataException();
            var value = JsonSerializer.Deserialize<FixedPublication>(file) ?? throw new InvalidDataException();
            value.Validate();
            return value;
        }
        catch (FileNotFoundException) { return null; }
    }

    private static string? FileDigest(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file));
        }
        catch (FileNotFoundException) { return null; }
    }

    private static async Task SavePublicationAsync(FixedPublication value)
    {
        value.Validate();
        await WriteAsync(Journal, JsonSerializer.Serialize(value));
        if (!OperatingSystem.IsLinux()) return;
        var fd = open(Root, 0x10000); // O_DIRECTORY
        if (fd < 0) throw new IOException();
        try { if (fsync(fd) != 0) throw new IOException(); }
        finally { close(fd); }
    }

    [DllImport("libc")] private static extern int open(string path, int flags);
    [DllImport("libc")] private static extern int fsync(int fd);
    [DllImport("libc")] private static extern int close(int fd);

    private static async Task<PrivilegedOperationResult> PublicationEvidenceAsync(PrivilegedOperationRequest request)
    {
        var record = ReadPublication(Journal);
        if (record is null || record.OperationId != request.OperationId) return Failure("proxy_server.publication_unconfirmed");
        RequireInstalled();
        if (record.Outcome == ProxyServerPublicationOutcome.InFlight)
        {
            if (request.Operation == PrivilegedOperationKind.ProxyServerPublicationReceipt) return Json(record.Receipt());
            record = await CompensateAsync(record);
        }
        return record.Matches(request.OperationId, await StatusAsync(), FileDigest(Config))
            ? Json(record.Receipt()) : Failure("proxy_server.publication_unconfirmed");
    }

    private static async Task<PrivilegedOperationResult> PublishFixedAsync(PrivilegedOperationRequest request, ProxyServerMaterial material)
    {
        var rendered = SingBoxConfiguration.Render(material);
        var validate = request.Operation == PrivilegedOperationKind.ProxyServerValidate;
        var candidate = Path.Combine(Root, "candidate.json");
        FixedPublication? attempt = null;
        if (!validate)
        {
            if (request.Operation != PrivilegedOperationKind.ProxyServerApply || request.OperationId is not { } id
                || id == Guid.Empty || ReadPublication(Journal)?.OperationId == id)
                return Failure("proxy_server.publication_unconfirmed");
            var status = await StatusAsync();
            if (status.RecoveryRequired) return Failure("proxy_server.recovery_required");
            if (status.ProblemCode is not null) return Failure(status.ProblemCode);
            attempt = new(id, Hash(rendered), status.ConfigurationHash, FileDigest(Config), status.Running,
                ProxyServerPublicationOutcome.Rejected);
            attempt.Validate();
        }

        try
        {
            foreach (var inbound in material.Configuration.Inbounds.Where(i => i.Enabled && i.Protocol == ProxyServerProtocol.VlessReality))
            {
                var addresses = await System.Net.Dns.GetHostAddressesAsync(inbound.HandshakeHost).WaitAsync(TimeSpan.FromSeconds(10));
                if (addresses.Length == 0 || addresses.Any(a => !SingBoxConfiguration.PublicAddress(a)))
                    return Failure("proxy_server.handshake_address_forbidden");
            }
            await WriteAsync(candidate, rendered);
            await CheckAsync(candidate);
            if (attempt == null) return Json(new ProxyServerValidation(true, []));
            if (attempt.PreviousFileHash != null)
                await WriteAsync(Previous, await File.ReadAllTextAsync(Config));
            else File.Delete(Previous);
            if (FileDigest(Previous) != attempt.PreviousFileHash || FileDigest(Config) != attempt.PreviousFileHash
                || FileDigest(candidate) != attempt.CandidateHash) return Failure("proxy_server.configuration_drift");
            attempt = attempt with { Outcome = ProxyServerPublicationOutcome.InFlight };
            await SavePublicationAsync(attempt);
            try
            {
                if (attempt.WasRunning) await StopAsync();
                File.Move(candidate, Config, true);
                if (OperatingSystem.IsWindows())
                    await WindowsComponentService.InstallAsync(ComponentKind.SingBox, Root, Binary, Config, true, appliedIdentity: attempt.CandidateHash);
                if (attempt.WasRunning) await StartAsync();
                await WriteAsync(Published, attempt.CandidateHash);
                var applied = await StatusAsync();
                if (applied.ProblemCode != null || applied.Running != attempt.WasRunning || FileDigest(Config) != attempt.CandidateHash)
                    throw new IOException();
            }
            catch
            {
                try { await CompensateAsync(attempt); }
                catch { return Failure("proxy_server.recovery_required"); }
                return Failure("proxy_server.config_apply_failed");
            }
            // Once switched, a failed acknowledgement must not trigger a second switch.
            await SavePublicationAsync(attempt with { Outcome = ProxyServerPublicationOutcome.Committed });
            return Json(await StatusAsync());
        }
        finally
        {
            try { if (attempt?.Outcome == ProxyServerPublicationOutcome.Rejected) await SavePublicationAsync(attempt); }
            finally { File.Delete(candidate); }
        }
    }

    private static async Task<FixedPublication> CompensateAsync(FixedPublication attempt)
    {
        var status = await StatusAsync();
        if (!status.RecoveryRequired || !attempt.CanRestore(FileDigest(Config), FileDigest(Previous), status.ConfigurationHash))
            throw new IOException();
        // A recovered file may contain credentials which have since expired. Do not launch
        // a restored configuration without a fresh authorization check from the Server.
        await StopAsync();
        if (OperatingSystem.IsLinux()) await SystemctlAsync("disable");
        if (attempt.PreviousFileHash != null)
        {
            await WriteAsync(Config, await File.ReadAllTextAsync(Previous));
            if (FileDigest(Config) != attempt.PreviousFileHash) throw new IOException();
        }
        else File.Delete(Config);
        if (attempt.PreviousHash is { } previous)
        {
            await CheckAsync(Config);
            if (OperatingSystem.IsWindows())
                await WindowsComponentService.InstallAsync(ComponentKind.SingBox, Root, Binary, Config, false, appliedIdentity: previous);
            await WriteAsync(Published, previous);
        }
        else
        {
            if (OperatingSystem.IsWindows()) await WindowsComponentService.RemoveAsync(ComponentKind.SingBox, Root);
            File.Delete(Published);
        }
        var after = await StatusAsync();
        if (after.Running || after.ProblemCode != null || after.ConfigurationHash != attempt.PreviousHash
            || FileDigest(Config) != attempt.PreviousFileHash || after.BootEnabled != false &&
                (!OperatingSystem.IsWindows() || attempt.PreviousHash != null))
            throw new IOException();
        var compensated = attempt with { Outcome = ProxyServerPublicationOutcome.Compensated };
        await SavePublicationAsync(compensated);
        return compensated;
    }
}
