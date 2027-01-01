# Shared by both Windows modes. Load this before the uninstaller detaches
# the release. The stopped file set is never opened through SQLite.
if (-not ('RelaxKonOS.StoppedDatabases' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS {
    public static class StoppedDatabases {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, ExactSpelling=true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, [Out] uint[] info);

        static void Require(bool valid) {
            if (!valid) throw new InvalidDataException("Invalid stopped database set.");
        }
        static IEnumerable<string> Members() {
            foreach (string db in new[] { "relaxkonos.db", "security-audit.db", "event-alerts.db" })
                foreach (string suffix in new[] { "", "-wal", "-journal" })
                    yield return db + suffix;
        }
        // OPEN_REPARSE_POINT, deny replacement and hold each directory handle
        // through publication. Never follow a final link or accept a hard link.
        static SafeFileHandle Open(string path, bool directory, bool replacing = false, bool optional = false) {
            var handle = CreateFileW(path, directory ? 0x80u : (replacing ? 0x80010000u : 0x80000000u),
                directory ? 3u : 1u, IntPtr.Zero, 3, directory ? 0x02200000u : 0x00200000u, IntPtr.Zero);
            if (handle.IsInvalid) {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if ((error == 2 || error == 3) && optional) return null;
                if (error == 2 && !directory) return null;
                throw new Win32Exception(error);
            }
            var info = new uint[13];
            if (!GetFileInformationByHandle(handle, info) || (info[0] & 0x410) != (directory ? 0x10 : 0)
                || (!directory && info[10] != 1)) {
                handle.Dispose();
                throw new InvalidDataException("Unsafe stopped database path.");
            }
            return handle;
        }
        public static SafeFileHandle LockDirectory(string path) {
            return Open(path, true);
        }
        static FileStream Read(string path) {
            var handle = Open(path, false);
            return handle == null ? null : new FileStream(handle, FileAccess.Read);
        }
        public static FileStream OpenDocument(string path) {
            var file = Open(path, false, false, true);
            return file == null ? null : new FileStream(file, FileAccess.Read);
        }
        public static FileStream OpenRemovalDocument(string path) {
            var file = Open(path, false, true);
            if (file == null) throw new InvalidDataException("Missing removal document.");
            return new FileStream(file, FileAccess.Read);
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, ExactSpelling=true)]
        static extern bool CreateDirectoryW(string path, IntPtr security);
        public static void CreateWorkspace(string path) {
            if (!CreateDirectoryW(path, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        public static string WorkspaceStamp(SafeFileHandle file, bool directory) {
            var info = new uint[13];
            if (file.IsInvalid || !GetFileInformationByHandle(file, info) ||
                (info[0] & 0x410) != (directory ? 0x10 : 0) || (!directory && info[10] != 1))
                throw new InvalidDataException("Unverified coordinator entry.");
            return String.Format("{0:x8}:{1:x8}{2:x8}", info[7], info[11], info[12]);
        }
        public static void RemoveEmptyWorkspace(string path, string stamp) {
            using (var folder = CreateFileW(path, 0x10080u, 3, IntPtr.Zero, 3, 0x02200000u, IntPtr.Zero)) {
                if (WorkspaceStamp(folder, true) != stamp) throw new InvalidDataException("Changed coordinator directory.");
                uint remove = 1;
                if (!SetFileInformationByHandle(folder, 4, ref remove, 4))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        public static void DeleteOnClose(FileStream stream) {
            // FileDispositionInfo on the already validated, delete-capable handle.
            uint remove = 1;
            if (!SetFileInformationByHandle(stream.SafeFileHandle, 4, ref remove, 4))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        public static void RequireEmptyStore(string root) {
            using (var parent = Open(root, true, false, true)) {
                if (parent == null) return;
                using (var state = Read(Path.Combine(root, "install-state.json"))) Require(state == null);
                string deployment = Path.Combine(root, "deployment");
                using (var folder = Open(deployment, true, false, true)) {
                    if (folder != null) {
                        using (var keys = Read(Path.Combine(deployment, "appsettings.host.json"))) Require(keys == null);
                        using (var snapshot = Read(Path.Combine(deployment, ".purge-sqlite"))) Require(snapshot == null);
                    }
                }
                string server = Path.Combine(root, "server");
                using (var folder = Open(server, true, false, true)) {
                    if (folder != null) {
                        using (var entries = Directory.EnumerateFileSystemEntries(server).GetEnumerator())
                            Require(!entries.MoveNext());
                    }
                }
            }
        }
        static string Copy(Stream source, Stream output, long size) {
            var buffer = new byte[131072];
            using (var sha = SHA256.Create()) {
                while (size > 0) {
                    int count = source.Read(buffer, 0, (int)Math.Min(buffer.Length, size));
                    Require(count > 0);
                    sha.TransformBlock(buffer, 0, count, buffer, 0);
                    output.Write(buffer, 0, count);
                    size -= count;
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }
        public static string CopyWorkspaceFile(FileStream source, FileStream output) {
            return Copy(source, output, source.Length);
        }
        public static string Digest(Stream stream) {
            stream.Position = 0;
            return Copy(stream, Stream.Null, stream.Length);
        }
        // The stream has no caller-supplied paths. Negative one means absent;
        // empty WAL and rollback files carry no recoverable transactions.
        static void Pack(string server, string binding, Stream output, List<FileStream> removing = null,
                         Dictionary<string, FileStream> restored = null) {
            var writer = new BinaryWriter(output, Encoding.UTF8, true);
            writer.Write(binding);
            bool present = false;
            foreach (string name in Members()) {
                FileStream file;
                if (restored != null && restored.TryGetValue(name, out file)) {
                    // Newly restored files are still exclusively open. Check
                    // link count again and hash through the pinned handle.
                    WorkspaceStamp(file.SafeFileHandle, false);
                    file.Position = 0;
                } else {
                    var handle = Open(Path.Combine(server, name), false, removing != null);
                    file = handle == null ? null : new FileStream(handle, FileAccess.Read);
                    if (removing != null && file != null) removing.Add(file);
                    if (restored != null && file != null) restored.Add(name, file);
                }
                try {
                    bool main = name.EndsWith(".db", StringComparison.Ordinal);
                    if (main) present = file != null;
                    Require(name != "relaxkonos.db" || present);
                    if (file == null || (!main && file.Length == 0)) {
                        writer.Write(-1L);
                        continue;
                    }
                    Require(present && file.Length > 0);
                    writer.Write(file.Length);
                    file.CopyTo(output);
                } finally {
                    if (removing == null && restored == null && file != null) file.Dispose();
                }
            }
            writer.Flush();
        }
        static void Verify(string server, string binding, string expected, List<FileStream> removing = null,
                           Dictionary<string, FileStream> restored = null) {
            using (var sha = SHA256.Create())
            using (var output = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write)) {
                Pack(server, binding, output, removing, restored);
                output.FlushFinalBlock();
                Require(BitConverter.ToString(sha.Hash).Replace("-", "") == expected);
            }
        }
        // Create with the final DACL and no sharing. The handle must have
        // DELETE access so that a process exit drops the uncommitted stream.
        [StructLayout(LayoutKind.Sequential)]
        struct SecurityAttributes {
            public int Length;
            public IntPtr Descriptor;
            public int Inherit;
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, ExactSpelling=true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, ref SecurityAttributes security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint value, uint length);

        static SafeFileHandle CreatePrivateFile(string path, byte[] descriptor) {
            var pin = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
            try {
                var attributes = new SecurityAttributes {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)), Descriptor = pin.AddrOfPinnedObject()
                };
                // GENERIC_READ | GENERIC_WRITE | DELETE, CREATE_NEW, DELETE_ON_CLOSE | OPEN_REPARSE_POINT
                var file = CreateFileW(path, 0xc0010000u, 0, ref attributes, 1, 0x04200000u, IntPtr.Zero);
                if (!file.IsInvalid) return file;
                int error = Marshal.GetLastWin32Error();
                file.Dispose();
                throw new Win32Exception(error);
            } finally { pin.Free(); }
        }
        static void KeepOnClose(FileStream stream) {
            // FileDispositionInfoEx: clear the on-close delete set at creation.
            uint flags = 8; // FILE_DISPOSITION_ON_CLOSE without FILE_DISPOSITION_DELETE
            if (!SetFileInformationByHandle(stream.SafeFileHandle, 21, ref flags, 4))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            // The data flush preceded any rename and the disposition change.
            // Flush both before restoring another member or deleting originals.
            stream.Flush(true);
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] buffer, uint length);
        static void RenameWithoutReplacement(SafeFileHandle file, string target) {
            // FILE_RENAME_INFO starts with a zero ReplaceIfExists and a null
            // RootDirectory, aligned to pointer size. Keep the same exclusive
            // delete-on-close handle through publication.
            byte[] name = Encoding.Unicode.GetBytes(target);
            int offset = IntPtr.Size * 2;
            byte[] info = new byte[offset + 4 + name.Length + 2];
            Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, info, offset, 4);
            Buffer.BlockCopy(name, 0, info, offset + 4, name.Length);
            if (!SetFileInformationByHandle(file, 3, info, (uint)info.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IoStatusBlock {
            public IntPtr Status, Information;
        }
        [DllImport("ntdll.dll")]
        static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock result,
            byte[] buffer, uint size, int infoClass);
        [DllImport("ntdll.dll")]
        static extern uint RtlNtStatusToDosError(int status);

        // Publish the new name while the original name is still delete-on-close.
        // Renaming that handle instead would delete the *target* on process exit.
        static void LinkRecord(SafeFileHandle file, string target, bool replace) {
            // FILE_LINK_INFORMATION, null RootDirectory, absolute NT path.
            byte[] name = Encoding.Unicode.GetBytes(@"\??\" + target);
            int offset = IntPtr.Size * 2;
            byte[] info = new byte[offset + 4 + name.Length + 2];
            info[0] = (byte)(replace ? 1 : 0);
            Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, info, offset, 4);
            Buffer.BlockCopy(name, 0, info, offset + 4, name.Length);
            IoStatusBlock result;
            int status = NtSetInformationFile(file, out result, info, (uint)info.Length, 11);
            if (status != 0) {
                int error = (int)RtlNtStatusToDosError(status);
                throw new IOException(new Win32Exception(error).Message, unchecked((int)0x80070000) | error);
            }
        }
        // Keep both the old file and its flushed, delete-on-close replacement open
        // from uninstall freeze until the coordinator authorizes program removal.
        public sealed class PendingRecord : IDisposable {
            readonly string target;
            readonly System.Collections.Generic.Stack<IDisposable> parents;
            FileStream prior, record;
            public string Expected { get; private set; }

            public PendingRecord(string target, byte[] bytes, byte[] descriptor, string priorDigest,
                    bool requireAbsent, System.Collections.Generic.Stack<IDisposable> parents) {
                this.target = target;
                this.parents = parents;
                try {
                    var existing = Open(target, false, true);
                    if (existing != null) {
                        try { prior = new FileStream(existing, FileAccess.Read); }
                        catch { existing.Dispose(); throw; }
                        if (requireAbsent) throw new InvalidDataException("Unexpected existing configuration.");
                        VerifyPrior();
                    }
                    if (!String.IsNullOrEmpty(priorDigest) && (prior == null ||
                        prior.Length > 1024 * 1024 || Digest(prior) != priorDigest))
                        throw new InvalidDataException("Installation record changed before publication.");
                    string temporary = Path.Combine(Path.GetDirectoryName(target), Guid.NewGuid().ToString("N") + ".tmp");
                    var handle = CreatePrivateFile(temporary, descriptor);
                    try { record = new FileStream(handle, FileAccess.ReadWrite); }
                    catch { handle.Dispose(); throw; }
                    using (var input = new MemoryStream(bytes, false))
                        Expected = Copy(input, record, bytes.Length);
                    record.Flush(true);
                    Require(Digest(record) == Expected);
                } catch { Dispose(); throw; }
            }
            void VerifyPrior() {
                var info = new uint[13];
                if (!GetFileInformationByHandle(prior.SafeFileHandle, info) || info[10] != 1 ||
                    (info[0] & 0x411) != 0) throw new InvalidDataException("Unsafe or read-only installation file.");
            }
            public string OriginalDigest() {
                VerifyPrior();
                return Digest(prior);
            }
            public string Publish() {
                if (record == null) throw new ObjectDisposedException("PendingRecord");
                try {
                    var handle = record.SafeFileHandle;
                    bool replace = prior != null;
                    if (replace) {
                        VerifyPrior();
                        // NTFS requires the old handle to close before link replacement.
                        prior.Dispose();
                    }
                    LinkRecord(handle, target, replace);
                    record.Dispose();
                    using (OpenVerifiedRecord(target, Expected)) { }
                    return Expected;
                } finally { Dispose(); }
            }
            public void Dispose() {
                try {
                    if (record != null) record.Dispose();
                } finally {
                    record = null;
                    if (prior != null) prior.Dispose();
                    prior = null;
                    while (parents.Count != 0) parents.Pop().Dispose();
                }
            }
        }
        public static FileStream OpenVerifiedRecord(string target, string expected) {
            var saved = Read(target);
            if (saved == null) throw new InvalidDataException("Missing installation file.");
            try {
                if (Digest(saved) != expected) throw new InvalidDataException("Changed installation file.");
                return saved;
            } catch {
                saved.Dispose();
                throw;
            }
        }
        public static void Stage(string server, string path, string binding, byte[] descriptor, Func<string, bool> commit) {
            string expected;
            using (var handle = CreatePrivateFile(path, descriptor)) {
                using (var output = new FileStream(handle, FileAccess.ReadWrite)) {
                    Pack(server, binding, output);
                    output.Flush(true);
                    expected = Digest(output);
                    Verify(server, binding, expected);
                    Require(commit(expected));
                    KeepOnClose(output);
                }
            }
            // Only allow the caller to delete originals after reopening the
            // committed file by name and verifying its contents after close.
            using (var committed = Read(path)) {
                Require(committed != null && Digest(committed) == expected);
                // Registration and its readback can take place after the last source read.
                // Preserve the registered copy and any newer originals if they diverge.
                Verify(server, binding, expected);
            }
        }
        public static bool IsMember(string name) {
            foreach (string member in Members())
                if (String.Equals(name, member, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        public static void RemoveOriginals(string server, string binding, string expected) {
            // Hold every member with read and delete access, sharing only
            // reads. Never reopen a verified path to delete its contents.
            var files = new List<FileStream>();
            try {
                Verify(server, binding, expected, files);
                foreach (var file in files) DeleteOnClose(file);
            } finally {
                foreach (var file in files) file.Dispose();
            }
        }
        public static FileStream OpenRecoveryCopy(string path) {
            var handle = Open(path, false, true);
            return handle == null ? null : new FileStream(handle, FileAccess.Read);
        }
        public static void Restore(string server, FileStream source, string binding, string expected) {
            if (source == null) {
                // Only a complete, independently restored set is sufficient.
                Verify(server, binding, expected);
                return;
            }
            var restored = new Dictionary<string, FileStream>();
            try {
                Require(Digest(source) == expected);
                source.Position = 0;
                var reader = new BinaryReader(source, Encoding.UTF8, true);
                Require(reader.ReadString() == binding);
                var missing = new Dictionary<string, long[]>();
                foreach (string name in Members()) {
                    long size = reader.ReadInt64();
                    Require(size == -1 || (size > 0 && size <= source.Length - source.Position));
                    var file = Read(Path.Combine(server, name));
                    if (file != null) restored.Add(name, file);
                    if (size == -1) {
                        Require(file == null || (!name.EndsWith(".db", StringComparison.Ordinal) && file.Length == 0));
                    } else if (file == null) {
                        missing.Add(name, new long[] { source.Position, size });
                        source.Position += size;
                    } else {
                        Require(file.Length == size && Digest(file) == Copy(source, Stream.Null, size));
                    }
                }
                Require(source.Position == source.Length);
                foreach (var row in missing) {
                    string temporary = Path.Combine(server, ".restore-" + Guid.NewGuid().ToString("N"));
                    source.Position = row.Value[0];
                    var created = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite,
                        FileShare.None, 4096, FileOptions.DeleteOnClose);
                    restored.Add(row.Key, created);
                    string digest = Copy(source, created, row.Value[1]);
                    created.Flush(true);
                    Require(Digest(created) == digest);
                    RenameWithoutReplacement(created.SafeFileHandle, Path.Combine(server, row.Key));
                    KeepOnClose(created);
                }
                Verify(server, binding, expected, null, restored);
                // Discard only the verified copy, with every member pinned.
                WorkspaceStamp(source.SafeFileHandle, false);
                DeleteOnClose(source);
                source.Dispose();
            } finally {
                foreach (var file in restored.Values) file.Dispose();
            }
        }
    }
}
'@
}


# Distinguish a new store from an installation whose record or private keys
# disappeared. Do not create a new signing identity over auxiliary databases.
function Assert-NewServerStore([string]$Root) {
    try { [RelaxKonOS.StoppedDatabases]::RequireEmptyStore($Root) }
    catch { throw 'Unclaimed server data. Restore the original installation record and identity before installing.' }
}

function Read-InstallationDocument([IO.FileStream]$Stream) {
    # ConvertFrom-Json can collapse duplicate names. Check decoded keys before
    # using any of them to select an identity, mode or directory.
    $Stream.Position = 0
    $reader = [IO.StreamReader]::new($Stream, [Text.UTF8Encoding]::new($false,$true), $true, 4096, $true)
    try { $json = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($PSVersionTable.PSEdition -eq 'Desktop') { Add-Type -AssemblyName System.Runtime.Serialization }
    $xml = [Runtime.Serialization.Json.JsonReaderWriterFactory]::CreateJsonReader(
        [Text.Encoding]::UTF8.GetBytes($json), [Xml.XmlDictionaryReaderQuotas]::Max)
    try {
        $objects = @{}
        while ($xml.Read()) {
            if ($xml.NodeType -ne [Xml.XmlNodeType]::Element) { continue }
            $depth = $xml.Depth
            $parent = $objects[($depth - 1)]
            if ($null -ne $parent) {
                $name = if ($xml.NamespaceURI -eq 'item') { $xml.GetAttribute('item') } else { $xml.LocalName }
                if (!$parent.Add($name)) { throw 'Duplicate installation field.' }
            }
            if ($xml.GetAttribute('type') -eq 'object') {
                $objects[$depth] = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            } else {
                if (!$depth) { throw 'Expected an installation object.' }
                $objects.Remove($depth)
            }
        }
    } finally { $xml.Dispose() }
    return ($json | ConvertFrom-Json -ErrorAction Stop)
}

function Get-TunnelWatchPolicy($Settings) {
    $alerts = $Settings.EventAlerts
    if ($null -eq $alerts) { return $null }
    if ($alerts -isnot [pscustomobject]) { throw 'Invalid event alert settings.' }
    $enabled = $true
    if ($alerts.PSObject.Properties['Enabled']) {
        if ($alerts.Enabled -isnot [bool]) { throw 'Invalid event alert switch.' }
        $enabled = $alerts.Enabled
    }
    $result = @{ Enabled = $enabled }
    if ($alerts.PSObject.Properties['TunnelServiceId'] -or $alerts.PSObject.Properties['TunnelDefinitionId']) {
        foreach ($key in 'TunnelServiceId','TunnelDefinitionId') {
            $id = [guid]::Empty
            if ($alerts.$key -isnot [string] -or ![guid]::TryParse($alerts.$key, [ref]$id) -or $id -eq [guid]::Empty) {
                throw 'Two valid tunnel watch identifiers are required.'
            }
            $result[$key] = $id.ToString('D')
        }
    }
    if ($alerts.PSObject.Properties['TunnelSampleSeconds']) {
        $interval = $alerts.TunnelSampleSeconds
        if (($interval -isnot [int] -and $interval -isnot [long]) -or $interval -lt 5 -or $interval -gt 60) {
            throw 'Invalid tunnel sample interval.'
        }
        $result.TunnelSampleSeconds = $interval
    }
    $docker = $false
    foreach ($key in 'DockerServiceProbeEnabled','DockerApiProbeEnabled','DockerInventoryProbeEnabled','DockerPingProbeEnabled',
            'DockerContainerListProbeEnabled','DockerImageListProbeEnabled','DockerNetworkListProbeEnabled','DockerVolumeListProbeEnabled',
            'DockerVersionProbeEnabled','DockerNetworkInspectProbeEnabled') {
        if (!$alerts.PSObject.Properties[$key]) { continue }
        if ($alerts.$key -isnot [bool]) { throw 'Invalid Docker watch switch.' }
        $result[$key] = $alerts.$key
        $docker = $docker -or $alerts.$key
    }
    foreach ($key in 'DockerContainerInspectId','DockerContainerStatsId','DockerContainerLogsId',
            'DockerImageInspectId','DockerTargetNetworkInspectId','DockerVolumeInspectName') {
        if (!$alerts.PSObject.Properties[$key]) { continue }
        $pattern = switch ($key) {
            'DockerImageInspectId' { '\Asha256:[a-f0-9]{64}\z' }
            'DockerVolumeInspectName' { '\A[A-Za-z0-9][A-Za-z0-9_.-]{1,254}\z' }
            default { '\A[a-f0-9]{64}\z' }
        }
        if ($alerts.$key -isnot [string] -or $alerts.$key -cnotmatch $pattern) { throw 'Invalid Docker watch target.' }
        $result[$key] = $alerts.$key
        $docker = $true
    }
    if ($alerts.PSObject.Properties['DockerSampleSeconds']) {
        $interval = $alerts.DockerSampleSeconds
        if (($interval -isnot [int] -and $interval -isnot [long]) -or $interval -lt 5 -or $interval -gt 60) {
            throw 'Invalid Docker watch interval.'
        }
        $result.DockerSampleSeconds = $interval
    }
    if ($alerts.PSObject.Properties['DockerStoppedSamples']) {
        $samples = $alerts.DockerStoppedSamples
        if (($samples -isnot [int] -and $samples -isnot [long]) -or $samples -lt 2 -or $samples -gt 10) {
            throw 'Invalid Docker stopped sample count.'
        }
        $result.DockerStoppedSamples = $samples
    }
    if (($result.TunnelServiceId -or $docker) -and $alerts.DatabasePath -and $alerts.DatabasePath -cne 'data/event-alerts.db') {
        throw 'Offline monitoring requires the installed event database.'
    }
    return $result
}

function Read-HostIdentityDocument([IO.FileStream]$Stream) {
    try {
        $settings = Read-InstallationDocument $Stream
        if ($settings.Jwt.Secret -isnot [string] -or $settings.Jwt.Secret.Trim().Length -lt 32 -or
            $settings.Observability.InstanceId -isnot [string] -or [guid]$settings.Observability.InstanceId -eq [guid]::Empty -or
            $settings.Observability.AuditHmacKey -isnot [string] -or
            [Convert]::FromBase64String($settings.Observability.AuditHmacKey).Length -lt 32) { throw 'Invalid fields.' }
        return $settings
    } catch { throw 'Invalid host identity. Restore the original installation keys before restarting.' }
}

function Read-BoundInstallationRecord([string]$DataRoot, [string]$InstallRoot, [string]$Mode, [ref]$RecordDigest) {
    $path = Join-Path $DataRoot 'install-state.json'
    $file = $null
    try {
        $file = [RelaxKonOS.StoppedDatabases]::OpenDocument($path)
        if (!$file) { return $null }
        if ($file.Length -gt 64KB) { throw [IO.InvalidDataException]::new() }
        if ($RecordDigest) { $RecordDigest.Value = (Get-FileHash -InputStream $file -Algorithm SHA256).Hash }
        $state = Read-InstallationDocument $file
        if (($state.schemaVersion -isnot [int] -and $state.schemaVersion -isnot [long]) -or $state.schemaVersion -ne 1 -or
            $state.installed -isnot [bool] -or $state.installationId -isnot [string] -or
            $state.installationId -cnotmatch '\Arki-[0-9a-f]{32}\z' -or
            $state.version -isnot [string] -or $state.version -cnotmatch '\A[0-9A-Za-z][0-9A-Za-z._-]{0,63}\z' -or
            $state.guardianEnabled -isnot [bool] -or $state.autoStart -isnot [bool] -or
            ($Mode -eq 'windowsUser' -and $state.guardianEnabled) -or
            $state.networkProfile -isnot [string] -or $state.networkProfile -notin 'local','lan' -or
            $state.fileAccess -isnot [string] -or $state.fileAccess -notin 'restricted','full','whitelist' -or
            $state.certificateMode -isnot [string] -or $state.certificateMode -notin 'none','custom','self-signed' -or
            !$state.PSObject.Properties['previousVersion'] -or
            ($null -ne $state.previousVersion -and ($state.previousVersion -isnot [string] -or
                $state.previousVersion -cnotmatch '\A[0-9A-Za-z][0-9A-Za-z._-]{0,63}\z')) -or
            $state.mode -isnot [string] -or $state.mode -cne $Mode -or
            $state.dataRoot -isnot [string] -or $state.installRoot -isnot [string] -or
            ![string]::Equals($state.installRoot,$InstallRoot,[StringComparison]::OrdinalIgnoreCase) -or
            ![string]::Equals($state.dataRoot,$DataRoot,[StringComparison]::OrdinalIgnoreCase) -or
            ($state.installed -and ($state.PSObject.Properties['retainedIdentitySha256'] -or
                $state.PSObject.Properties['purgeDatabaseSha256']))) { throw [IO.InvalidDataException]::new() }
        $scheme = if ($state.certificateMode -eq 'none') { 'http' } else { 'https' }
        $address = if ($state.networkProfile -eq 'lan') { '0.0.0.0' } else { '127.0.0.1' }
        if ($state.listenUrl -isnot [string] -or $state.listenUrl -cnotmatch ':([1-9][0-9]{0,4})\z' -or
            [int]$Matches[1] -gt 65535 -or $state.listenUrl -cne ($scheme + '://' + $address + ':' + $Matches[1])) {
            throw [IO.InvalidDataException]::new()
        }
        return $state
    } catch { throw 'Invalid installation record. Inspect retained data before reinstalling.' }
    finally { if ($file) { $file.Dispose() } }
}

function Read-ServerIdentity([string]$Root, [string]$Config, [string]$Program, [string]$InstallMode) {
    $state = Read-BoundInstallationRecord $Root $Program $InstallMode
    $stream = [RelaxKonOS.StoppedDatabases]::OpenDocument($Config)
    if ($stream) {
        try {
            $settings = Read-HostIdentityDocument $stream
            if ($state -and !$state.installed) { throw 'Unexpected active host identity during reinstall.' }
            if (!$state) { Assert-NewServerStore $Root }
            return $settings
        } finally { $stream.Dispose() }
    }
    $retained = Join-Path $Root 'deployment\appsettings.host.json'
    $stream = [RelaxKonOS.StoppedDatabases]::OpenDocument($retained)
    if (!$stream) {
        Assert-NewServerStore $Root
        return $null
    }
    try {
        if (!$state -or $state.installed -or $state.retainedIdentitySha256 -isnot [string] -or
            (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -cne $state.retainedIdentitySha256) {
            throw 'Invalid retained identity binding. Restore the matching installation record and identity.'
        }
        return Read-HostIdentityDocument $stream
    } finally { $stream.Dispose() }
}

function Write-InstallationFile([string]$Path, $Record, [string]$Mode, [switch]$PassThruDigest, [string]$PriorDigest, [switch]$Stage) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Record | ConvertTo-Json -Depth 5))
    $target = [IO.Path]::GetFullPath($Path)
    if ($target -ne $Path -or $target -notmatch '^[A-Za-z]:\\[^\\]' -or
        [IO.Path]::GetFileName($target) -notin 'install-state.json','appsettings.host.json') {
        throw 'Unexpected installation file.'
    }
    $digest = Publish-PrivateConfiguration $target $bytes $Mode -PriorDigest $PriorDigest -Stage:$Stage
    if ($Stage -or $PassThruDigest) { return $digest }
}

function Lock-ConfigurationParents([string] $Path, $Locks) {
    if ([IO.Path]::GetFullPath($Path) -cne $Path -or $Path -notmatch '^[A-Za-z]:\\[^\\]' -or
        $Path.Substring(2).Contains(':')) { throw 'Unexpected configuration path.' }
    $cursor = [IO.Path]::GetDirectoryName($Path)
    while ($cursor.Length -gt 3) {
        $Locks.Push([RelaxKonOS.StoppedDatabases]::LockDirectory($cursor))
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
}

# Apply the final DACL at creation, before the first byte, including during a version switch.
function Publish-PrivateConfiguration([string] $Path, [byte[]] $Bytes, [string] $Mode, [string] $ReaderSid, [string] $PriorDigest, [string] $PersonalOwnerSid, [switch] $Stage) {
    $name = [IO.Path]::GetFileName($Path)
    if ($name -notin 'install-state.json','appsettings.host.json','helper.json','appsettings.renewal.json',
        'appsettings.subscription.json','appsettings.proxy-expiry.json','appsettings.tunnel-watch.json') {
        throw 'Unexpected configuration file.'
    }
    if ($Mode -eq 'windowsUser') { $owner = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
    elseif ($Mode -eq 'windowsSystem') { $owner = 'S-1-5-32-544' }
    else { throw 'Unexpected installation scope.' }
    $acl = [Security.AccessControl.FileSecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    foreach ($sid in @('S-1-5-18',$owner)) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'Allow'))
    }
    if ($PersonalOwnerSid) {
        if ($Mode -ne 'windowsSystem' -or $ReaderSid -or
            $PersonalOwnerSid -cnotmatch '\AS-1-5-21-\d+-\d+-\d+-\d+\z' -or
            $Path -ine (Join-Path $env:ProgramFiles "RelaxKonOS-Personal\$PersonalOwnerSid\helper.json")) {
            throw 'Unexpected personal Helper configuration.'
        }
        $acl.SetOwner([Security.Principal.SecurityIdentifier]::new($owner))
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new($PersonalOwnerSid), 'Read', 'Allow'))
    }
    if ($ReaderSid) {
        if ($Mode -ne 'windowsSystem' -or $name -in 'install-state.json','helper.json' -or
            $ReaderSid -cnotmatch '\AS-1-5-80-(?:[0-9]+-){4}[0-9]+\z') { throw 'Unexpected configuration reader.' }
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new($ReaderSid), 'Read', 'Allow'))
    }
    $locks = [Collections.Generic.Stack[IDisposable]]::new()
    try {
        Lock-ConfigurationParents $Path $locks
        $requireAbsent = $PersonalOwnerSid -and !$PriorDigest
        $pending = [RelaxKonOS.StoppedDatabases+PendingRecord]::new(
            $Path,$Bytes,$acl.GetSecurityDescriptorBinaryForm(),$PriorDigest,$requireAbsent,$locks)
        if ($Stage) { return $pending }
        return $pending.Publish()
    } catch {
        while ($locks.Count) { $locks.Pop().Dispose() }
        throw
    }
}

function Invoke-StoppedDatabaseRecovery([string]$Root, [string]$Mode, $Record, [Func[string,bool]]$CommitSnapshot, [string]$RemoveWithRegistration) {
    $allowed = @('S-1-5-18','S-1-5-32-544')
    if ($Mode -eq 'windowsUser') { $allowed += [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
    elseif ($Mode -ne 'windowsSystem') { throw 'Unexpected database scope.' }
    $binding = "$Mode/$($Record.installationId)/$($Record.retainedIdentitySha256)"
    $deployment = Join-Path $Root 'deployment'
    $path = Join-Path $deployment '.purge-sqlite'
    $server = Join-Path $Root 'server'
    $locks = [Collections.Generic.Stack[IDisposable]]::new()
    try {
        $cursor = [IO.Path]::GetFullPath($Root)
        if ($cursor -ne $Root -or $cursor -notmatch '^[A-Za-z]:\\[^\\]') { throw 'Unsafe database root.' }
        while ($cursor.Length -gt 3) {
            $locks.Push([RelaxKonOS.StoppedDatabases]::LockDirectory($cursor))
            $cursor = [IO.Path]::GetDirectoryName($cursor)
        }
        $locks.Push([RelaxKonOS.StoppedDatabases]::LockDirectory($deployment))
        if ($PSBoundParameters.ContainsKey('RemoveWithRegistration')) {
            if ($null -ne $CommitSnapshot -or $RemoveWithRegistration -cnotmatch '\A[0-9A-F]{64}\z' -or
                $Record.installed -ne $false -or $Record.mode -cne $Mode -or $Record.dataRoot -ine $Root) {
                throw 'Invalid database removal scope.'
            }
            $locks.Push([RelaxKonOS.StoppedDatabases]::LockDirectory($server))
            $locks.Push([RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord((Join-Path $Root 'install-state.json'),$RemoveWithRegistration))
            $locks.Push([RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord((Join-Path $deployment 'appsettings.host.json'),$Record.retainedIdentitySha256))
            $locks.Push([RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord($path,$Record.purgeDatabaseSha256))
            [RelaxKonOS.StoppedDatabases]::RemoveOriginals($server,$binding,$Record.purgeDatabaseSha256)
            return
        }
        if ($null -eq $CommitSnapshot -and ![IO.Directory]::Exists($server)) {
            if (![IO.File]::Exists($path)) { throw 'Missing database recovery material.' }
            [void][IO.Directory]::CreateDirectory($server)
        }
        $locks.Push([RelaxKonOS.StoppedDatabases]::LockDirectory($server))
        if ($null -ne $CommitSnapshot) {
            $acl = [Security.AccessControl.FileSecurity]::new()
            $acl.SetAccessRuleProtection($true,$false)
            foreach ($sid in $allowed) {
                $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                    [Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'Allow'))
            }
            [RelaxKonOS.StoppedDatabases]::Stage($server,$path,$binding,$acl.GetSecurityDescriptorBinaryForm(),$CommitSnapshot)
            return
        }
        $copy = [RelaxKonOS.StoppedDatabases]::OpenRecoveryCopy($path)
        if ($null -ne $copy) {
            $locks.Push($copy)
            $acl = Get-Acl -LiteralPath $path -ErrorAction Stop
            if (!$acl.AreAccessRulesProtected -or $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $allowed) {
                throw 'Unexpected database copy owner or inheritance.'
            }
            foreach ($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
                if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $allowed) {
                    throw 'Unexpected database copy permissions.'
                }
            }
        }
        # Restored files inherit private access. The services installer grants
        # the new service identities their normal access before starting them.
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true,$false)
        foreach ($sid in $allowed) {
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                [Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ObjectInherit, ContainerInherit', 'None', 'Allow'))
        }
        if ($PSVersionTable.PSEdition -eq 'Core') {
            [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($server), $acl)
        } else { [IO.Directory]::SetAccessControl($server,$acl) }
        [RelaxKonOS.StoppedDatabases]::Restore($server,$copy,$binding,$Record.purgeDatabaseSha256)
    } finally {
        while ($locks.Count) { $locks.Pop().Dispose() }
    }
}
