using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Security.AccessControl;
using System.ServiceProcess;
using System.Text.Json;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>Windows SMB service detection/lifecycle through compiled ServiceController APIs.
/// Share publication reads fixed registry timestamps and the SMB configuration through WMI.
/// No caller-supplied registry path, command, or service name is accepted.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsSmbNativeOperations
{
    private const string ServiceName = "LanmanServer";
    public static Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request) => request.Operation switch
    {
        PrivilegedOperationKind.SmbDetect => Task.FromResult(Detect()),
        PrivilegedOperationKind.SmbPackageInstall => Task.FromResult(WindowsFileServerFeatureOperations.Install()),
        PrivilegedOperationKind.SmbServiceAction => Lifecycle(request.SmbServiceAction),
        PrivilegedOperationKind.SmbApplyWindowsPermissions => Task.FromResult(Permissions.Dispatch(request) is { } receipt
            ? Output(receipt) : Fail(PrivilegedProblemCode.InvalidRequest, "Invalid Windows permission submission.")),
        PrivilegedOperationKind.SmbPreviewWindowsPermissions => Task.FromResult(PreviewPermissions(request)),
        PrivilegedOperationKind.SmbApplyWindowsRemark => Task.FromResult(Remarks.Dispatch(request) is { } published
            ? Output(published) : Fail(PrivilegedProblemCode.InvalidRequest, "Invalid Windows remark submission.")),
        PrivilegedOperationKind.SmbPreviewWindowsRemark => Task.FromResult(PreviewRemark(request)),
        PrivilegedOperationKind.SmbObserveWindowsShares => Task.FromResult(ObserveShares(request)),
        PrivilegedOperationKind.SmbPreviewWindowsCreation or PrivilegedOperationKind.SmbCreateWindowsShare => Task.FromResult(CreateShare(request)),
        _ => Task.FromResult(Fail(PrivilegedProblemCode.UnsupportedOperation, "SMB operation is unavailable on Windows")),
    };
    private static PrivilegedOperationResult ObserveShares(PrivilegedOperationRequest request)
    {
        if (request.OperationId is not { } id || id == Guid.Empty ||
            request != new PrivilegedOperationRequest(request.Operation, OperationId: id,
                Version: request.Version, Correlation: request.Correlation))
            return Fail(PrivilegedProblemCode.InvalidRequest, "Invalid Windows share observation.");
        return Output(WindowsSmbInventory.Read(ReadPage, WindowsShareRegistry.Read));
    }

    private static PrivilegedOperationResult PreviewPermissions(PrivilegedOperationRequest request)
    {
        if (request.OperationId is not { } id || id == Guid.Empty ||
            request.SmbWindowsPermissions is not { } query || !query.IsValid() ||
            request != new PrivilegedOperationRequest(request.Operation, OperationId: id,
                Version: request.Version, Correlation: request.Correlation, SmbWindowsPermissions: query))
            return Fail(PrivilegedProblemCode.InvalidRequest, "Invalid Windows permission preview.");
        try
        {
            var evidence = Permissions.Preview(query);
            return evidence == null ? Fail(PrivilegedProblemCode.Conflict, "Windows permission evidence unavailable.")
                : Output(evidence);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or UnauthorizedAccessException
            or IOException or System.ComponentModel.Win32Exception)
        {
            return Fail(PrivilegedProblemCode.InternalError, "Windows permission preview unavailable.");
        }
    }

    private static PrivilegedOperationResult PreviewRemark(PrivilegedOperationRequest request)
    {
        if (request.OperationId is not { } id || id == Guid.Empty ||
            request.SmbWindowsRemark is not { } query || !query.IsValid() ||
            request != new PrivilegedOperationRequest(request.Operation, OperationId: id,
                Version: request.Version, Correlation: request.Correlation, SmbWindowsRemark: query))
            return Fail(PrivilegedProblemCode.InvalidRequest, "Invalid Windows remark preview.");
        try
        {
            var plan = Remarks.Prepare(query);
            return plan == null ? Fail(PrivilegedProblemCode.Conflict, "Windows share evidence unavailable.")
                : Output(new SmbWindowsRemarkEvidence(plan.After, plan.Proof));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or UnauthorizedAccessException
            or IOException or System.ComponentModel.Win32Exception)
        {
            return Fail(PrivilegedProblemCode.InternalError, "Windows remark preview unavailable.");
        }
    }

    internal static readonly WindowsRemarkTransaction Remarks = new(ReadShareSnapshot, SetRemark);

    private static WindowsShareSnapshot? ReadShareSnapshot(string name)
    {
        var generation = WindowsShareRegistry.Read();
        var row = GetShare(name);
        if (row == null) return null;
        var status = NetShareGetInfo(null, name, 1005, out var buffer);
        uint flags;
        try
        {
            if (status != 0 || buffer == IntPtr.Zero) return null;
            flags = unchecked((uint)Marshal.ReadInt32(buffer));
        }
        finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
        var security = WindowsSmbServerSecurity.Read();
        if (!security.Success || DecodeSecuritySnapshot(security) is not { } snapshot) return null;
        var healthy = IsLanmanServerRunning() && IsTcpPortListening();
        var confirmed = GetShare(name);
        return confirmed != null && Fingerprint(confirmed) == Fingerprint(row) && WindowsShareRegistry.Read() == generation
            ? new(confirmed, flags, snapshot.SnapshotHash, healthy, generation) : null;
    }

    internal static readonly WindowsPermissionTransaction Permissions = new(ReadShareSnapshot, ResolvesSid, SetPermissions);

    private static bool ResolvesSid(string value)
    {
        try
        {
            var sid = new SecurityIdentifier(value);
            return sid.Translate(typeof(NTAccount)) is NTAccount account &&
                sid.Equals(account.Translate(typeof(SecurityIdentifier)));
        }
        catch (IdentityNotMappedException) { return false; }
    }

    private static bool SetPermissions(WindowsShareSnapshot snapshot, byte[] descriptor)
    {
        var source = snapshot.Row;
        // Level 1501 cleared the existing remark on a live Windows host. At level 502
        // every non-ACL field comes from the just-verified row, never from the client.
        if (source.Type != 0 || source.Name == null || source.Path == null || IsDefaultShare(source.Name))
            return false;
        using var directory = ShareDirectorySecurity.PinForPublication(source.Path);
        var pinned = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
        try
        {
            var value = new ShareInfo502(source.Name, source.Type, source.Remark, source.Path, null, 0,
                pinned.AddrOfPinnedObject()) { MaxUses = source.MaxUses, Permissions = source.NativePermissions };
            return SameTarget(source, directory) && WindowsShareRegistry.Read() == snapshot.Generation &&
                SetSharePermissions(null, source.Name, 502, ref value, out _) == 0;
        }
        finally { pinned.Free(); }
    }

    [DllImport("Netapi32.dll", EntryPoint = "NetShareSetInfo", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SetSharePermissions(string? server, string name, int level, ref ShareInfo502 value, out uint error);

    // Pin the reviewed directory through the setter, including compensation.
    // Identical share definitions on the same directory still cannot prove creation continuity.
    private static bool SameTarget(WindowsShareRow source, ShareDirectorySecurity.WindowsDirectory directory) =>
        directory.Identity == source.DirectoryIdentity && source.Name is { } name &&
        Fingerprint(source) is { } revision && GetShare(name) is { } current && Fingerprint(current) == revision;

    private static bool SetRemark(WindowsShareSnapshot snapshot, string remark)
    {
        var source = snapshot.Row;
        if (source.Type != 0 || source.Name == null || source.Path == null || IsDefaultShare(source.Name))
            return false;
        using var directory = ShareDirectorySecurity.PinForPublication(source.Path);
        var value = new ShareInfo1004 { Remark = remark };
        return SameTarget(source, directory) && WindowsShareRegistry.Read() == snapshot.Generation &&
            SetShareRemark(null, source.Name, 1004, ref value, out _) == 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo1004
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Remark;
    }

    [DllImport("Netapi32.dll", EntryPoint = "NetShareSetInfo", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SetShareRemark(string? server, string name, int level, ref ShareInfo1004 value, out uint error);

    private static PrivilegedOperationResult Detect()
    {
        try
        {
            using var service = new ServiceController(ServiceName);
            var active = service.Status == ServiceControllerStatus.Running;
            var security = WindowsSmbServerSecurity.Read();
            // File Server adds the SMB Server WMI provider. A missing provider is therefore an
            // installable state on Windows Server, not a reason to block the Install action.
            if (!security.Success)
                return Output(new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.NotInstalled, null, active, false, FileServiceProblemCodes.NotInstalled));
            var securitySnapshot = DecodeSecuritySnapshot(security);
            if (securitySnapshot is null) return Fail(PrivilegedProblemCode.InternalError, "Windows SMB Server security snapshot was invalid");
            var port = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x => x.Port == 445);
            var state = active ? (port ? FileServiceRuntimeState.Running : FileServiceRuntimeState.Failed) : FileServiceRuntimeState.Stopped;
            var status = new FileServiceStatusDto(FileServiceProtocol.Smb, state, Environment.OSVersion.Version.ToString(), active, port,
                !securitySnapshot.Compliant ? FileServiceProblemCodes.WindowsSecurityConfigurationRequired
                    : state == FileServiceRuntimeState.Running ? null : port ? "file-services.smb.service_stopped" : "file-services.smb.port_unavailable");
            return new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(status)));
        }
        catch (InvalidOperationException) { return Fail(PrivilegedProblemCode.NotFound, "LanmanServer is unavailable"); }
        catch (System.ComponentModel.Win32Exception) { return Fail(PrivilegedProblemCode.AccessDenied, "LanmanServer access was denied"); }
    }
    private static SmbWindowsServerSecuritySnapshot? DecodeSecuritySnapshot(PrivilegedOperationResult result)
    {
        try { return result.OutputBase64 is null ? null : JsonSerializer.Deserialize<SmbWindowsServerSecuritySnapshot>(Convert.FromBase64String(result.OutputBase64)); }
        catch (JsonException) { return null; }
    }
    private static async Task<PrivilegedOperationResult> Lifecycle(SmbServiceAction? action)
    {
        if (action is null || action == SmbServiceAction.Reload) return Fail(PrivilegedProblemCode.InvalidRequest, "invalid LanmanServer lifecycle action");
        try
        {
            using var service = new ServiceController(ServiceName);
            if (action == SmbServiceAction.Stop) { if (service.Status != ServiceControllerStatus.Stopped) service.Stop(); service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); }
            else { if (service.Status == ServiceControllerStatus.Running && action == SmbServiceAction.Restart) { service.Stop(); service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); } if (service.Status != ServiceControllerStatus.Running) service.Start(); service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30)); }
            if (action != SmbServiceAction.Stop && (!IsLanmanServerRunning() || !IsTcpPortListening()))
                return Fail(PrivilegedProblemCode.InternalError, "Windows SMB port unavailable after service action");
            return new PrivilegedOperationResult(true);
        }
        catch (System.ServiceProcess.TimeoutException) { return Fail(PrivilegedProblemCode.TimedOut, "LanmanServer lifecycle timed out"); }
        catch (InvalidOperationException) { return Fail(PrivilegedProblemCode.NotFound, "LanmanServer is unavailable"); }
        catch (System.ComponentModel.Win32Exception) { return Fail(PrivilegedProblemCode.AccessDenied, "LanmanServer lifecycle was denied"); }
    }
    private static WindowsSharePage ReadPage(int cursor)
    {
        var status = NetShareEnum(null, 502, out var buffer, 256 * 1024, out var read, out _, ref cursor);
        try
        {
            if (status is not (0 or WindowsSmbInventory.MoreData)) return new(status, cursor, []);
            if (read > 8192 || read != 0 && buffer == IntPtr.Zero) throw new InvalidDataException();
            var rows = new List<WindowsShareRow>();
            var size = Marshal.SizeOf<ShareInfo502>();
            for (var index = 0; index < read; index++)
            {
                var info = Marshal.PtrToStructure<ShareInfo502>(IntPtr.Add(buffer, checked(index * size)));
                rows.Add(CopyRow(info));
            }
            return new(status, cursor, rows);
        }
        finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
    }

    private static WindowsShareRow CopyRow(ShareInfo502 info)
    {
        byte[]? bytes = null;
        if (info.SecurityDescriptor != IntPtr.Zero && info.Type == 0 && !IsDefaultShare(info.Name))
        {
            var length = GetSecurityDescriptorLength(info.SecurityDescriptor);
            if (length is > 0 and <= 65536)
            {
                bytes = new byte[length];
                Marshal.Copy(info.SecurityDescriptor, bytes, 0, length);
            }
        }
        string? identity = null;
        if (info.Type == 0 && !IsDefaultShare(info.Name) && !string.IsNullOrWhiteSpace(info.Path))
        {
            try
            {
                using var directory = ShareDirectorySecurity.PinForPublication(info.Path);
                identity = directory.Identity;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Preserve the native row for observation, without a writable revision.
            }
        }
        return new(info.Name, info.Path, info.Type, info.Remark, bytes, identity, info.MaxUses, info.Permissions);
    }
    private static PrivilegedOperationResult CreateShare(PrivilegedOperationRequest envelope)
    {
        var preview = envelope.Operation == PrivilegedOperationKind.SmbPreviewWindowsCreation;
        if (envelope.OperationId is not { } id || id == Guid.Empty || envelope.SmbShare is not { } request ||
            (preview ? envelope.SmbCreationEvidence != null : envelope.SmbCreationEvidence?.IsValid() != true) ||
            envelope != new PrivilegedOperationRequest(envelope.Operation, OperationId: id, SmbShare: request,
                SmbCreationEvidence: envelope.SmbCreationEvidence,
                Version: envelope.Version, Correlation: envelope.Correlation) ||
            request.Id != request.Name || !IsValid(request) || IsDefaultShare(request.Name))
            return Fail(PrivilegedProblemCode.InvalidRequest, "Invalid Windows SMB creation.");
        try
        {
            var generation = WindowsShareRegistry.Read();
            if (GetShare(request.Name) != null)
                return Fail(PrivilegedProblemCode.Conflict, "Windows SMB share already exists.");
            var security = WindowsSmbServerSecurity.Read();
            if (!security.Success || DecodeSecuritySnapshot(security) is not { } policy ||
                !IsLanmanServerRunning() || !IsTcpPortListening())
                return Fail(PrivilegedProblemCode.Conflict, "Windows SMB service evidence unavailable.");
            using var directory = ShareDirectorySecurity.PinForPublication(request.Path);
            var plan = WindowsShareCreationPlan.Prepare(request, policy.SnapshotHash, directory.Identity, generation, ResolvesSid);
            if (plan == null || WindowsShareRegistry.Read() != generation || !preview && plan.Evidence != envelope.SmbCreationEvidence)
                return Fail(PrivilegedProblemCode.Conflict, "Windows SMB creation evidence changed.");
            if (preview) return Output(plan.Evidence);
            var descriptor = plan.Descriptor;
            var descriptorMemory = Marshal.AllocHGlobal(descriptor.Length);
            try
            {
                Marshal.Copy(descriptor, 0, descriptorMemory, descriptor.Length);
                var info = new ShareInfo502(request.Name, 0, request.Description, request.Path, null, 0, descriptorMemory)
                {
                    MaxUses = uint.MaxValue,
                    Permissions = 0
                };
                if (WindowsShareRegistry.Read() != generation)
                    return Fail(PrivilegedProblemCode.Conflict, "Windows SMB creation evidence changed.");
                var status = NetShareAdd(null, 502, ref info, out _);
                if (status != 0) return Fail(status is ErrorAccessDenied ? PrivilegedProblemCode.AccessDenied : status is ErrorAlreadyExists ? PrivilegedProblemCode.Conflict : PrivilegedProblemCode.InternalError, "Windows SMB share apply failed");
            }
            finally { Marshal.FreeHGlobal(descriptorMemory); }
            var applied = GetShare(request.Name);
            if (applied is null || applied.Name != request.Name || applied.Path != request.Path ||
                (applied.Remark ?? "") != (request.Description ?? "") ||
                applied.MaxUses != uint.MaxValue ||
                applied.NativePermissions != 0 ||
                !SameDacl(descriptor, applied.Descriptor!) || Fingerprint(applied) is not { } digest)
                return Fail(PrivilegedProblemCode.Conflict, "Windows SMB share readback mismatch");
            if (!IsLanmanServerRunning() || !IsTcpPortListening())
            {
                return Fail(PrivilegedProblemCode.Conflict, "Windows SMB creation requires reconciliation");
            }
            var after = WindowsSmbServerSecurity.Read();
            if (digest != plan.Evidence.Fingerprint || !after.Success ||
                DecodeSecuritySnapshot(after)?.SnapshotHash != policy.SnapshotHash)
                return Fail(PrivilegedProblemCode.Conflict, "Windows SMB creation requires reconciliation");
            return Output(new SmbWindowsWriteReceipt(id, plan.Evidence));
        }
        catch (Exception exception) when (exception is ArgumentException or UnauthorizedAccessException or IOException) { return Fail(PrivilegedProblemCode.InvalidRequest, "invalid Windows SMB share request"); }
    }
    private static bool SameDacl(byte[] expected, byte[] actual)
    {
        static byte[]? Encode(byte[] bytes)
        {
            var acl = new RawSecurityDescriptor(bytes, 0).DiscretionaryAcl;
            if (acl is null) return null;
            var result = new byte[acl.BinaryLength];
            acl.GetBinaryForm(result, 0);
            return result;
        }
        return Encode(expected) is { } wanted && Encode(actual) is { } found && wanted.SequenceEqual(found);
    }

    private static WindowsShareRow? GetShare(string name)
    {
        var status = NetShareGetInfo(null, name, 502, out var value);
        try
        {
            if (status == ErrorNotFound) return null;
            if (status != 0) throw new System.ComponentModel.Win32Exception(status);
            var info = Marshal.PtrToStructure<ShareInfo502>(value);
            if (info.Type != 0 || IsDefaultShare(info.Name) || info.Name != name || string.IsNullOrWhiteSpace(info.Path))
                throw new ArgumentException("Unsupported Windows share.");
            var row = CopyRow(info);
            if (Fingerprint(row) is null) throw new ArgumentException("Unverified Windows share or directory.");
            return row;
        }
        finally { if (value != IntPtr.Zero) NetApiBufferFree(value); }
    }

    private static string? Fingerprint(WindowsShareRow row) => WindowsSmbInventory.Describe(row).Fingerprint();

    private static bool IsValid(SmbManagedShareRequest share)
    {
        if (share.Permissions is not { Count: <= 128 } || share.Id != share.Name || share.Name is not { Length: > 0 and <= 80 } || share.Name.Any(c => char.IsControl(c) || c is '\\' or '/' or '[' or ']' or '=')) return false;
        if (!Path.IsPathFullyQualified(share.Path) || share.Description?.Any(char.IsControl) == true) return false;
        try { return share.Permissions.All(p => p is { Access: "Read" or "ReadWrite", Principal.Length: > 0 and <= 256 } && new SecurityIdentifier(p.Principal).Value == p.Principal); }
        catch (ArgumentException) { return false; }
    }
    private static bool IsDefaultShare(string? name) => string.IsNullOrWhiteSpace(name) || name.Equals("IPC$", StringComparison.OrdinalIgnoreCase) || name.EndsWith('$');
    private static bool IsTcpPortListening() => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x => x.Port == 445);
    private static bool IsLanmanServerRunning() { using var service = new ServiceController(ServiceName); return service.Status == ServiceControllerStatus.Running; }
    private static PrivilegedOperationResult Output<T>(T result) => new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(result)));
    private const int ErrorAlreadyExists = 2118, ErrorAccessDenied = 5, ErrorNotFound = 2310;
    // Native SHARE_INFO_502 includes three DWORD fields between remark and path. Omitting them
    // shifts every following pointer during NetShareEnum unmarshalling, which can dereference an
    // invalid address and terminate the Helper with AccessViolationException.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo502
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? Name;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Remark;
        public uint Permissions;
        public uint MaxUses;
        public uint CurrentUses;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Path;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Password;
        public uint Reserved;
        public IntPtr SecurityDescriptor;

        public ShareInfo502(string name, uint type, string? remark, string path, string? password, uint reserved, IntPtr securityDescriptor)
        {
            Name = name;
            Type = type;
            Remark = remark;
            Permissions = 0;
            MaxUses = uint.MaxValue;
            CurrentUses = 0;
            Path = path;
            Password = password;
            Reserved = reserved;
            SecurityDescriptor = securityDescriptor;
        }
    }
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareEnum(string? server, int level, out IntPtr buffer, uint preferredMaximumLength, out uint entriesRead, out uint totalEntries, ref int resumeHandle);
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareGetInfo(string? server, string netName, int level, out IntPtr buffer);
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareAdd(string? server, int level, ref ShareInfo502 buffer, out uint parameterError);
    [DllImport("Netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);
    [DllImport("Advapi32.dll")] private static extern int GetSecurityDescriptorLength(IntPtr securityDescriptor);
    private static PrivilegedOperationResult Fail(PrivilegedProblemCode code, string error) => new(false, 1, Error: error, ProblemCode: code);
}
