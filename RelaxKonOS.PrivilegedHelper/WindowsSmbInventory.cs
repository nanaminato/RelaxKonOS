using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed record WindowsShareRow(string? Name, string? Path, uint Type, string? Remark, byte[]? Descriptor,
    string? DirectoryIdentity, uint MaxUses = uint.MaxValue, uint NativePermissions = 0);
internal sealed record WindowsSharePage(int Status, int Cursor, IReadOnlyList<WindowsShareRow> Rows);

[SupportedOSPlatform("windows")]
internal static class WindowsSmbInventory
{
    internal const int MoreData = 234;

    internal static SmbWindowsInventory Read(Func<int, WindowsSharePage> read,
        Func<WindowsShareGeneration> generation)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cursors = new HashSet<int> { 0 };
        var items = new List<SmbWindowsItem>();
        var cursor = 0;
        var remaining = 4 * 1024 * 1024;
        var complete = true;
        try
        {
            // This stamp can invalidate an observation, never prove share ownership.
            // A machine without readable registry evidence can still show its first page.
            var baseline = Stamp();
            for (var page = 0; page < 256; page++)
            {
                if (page > 0 && (baseline == null || Stamp() != baseline)) break;
                var result = read(cursor);
                if (result.Status is not (0 or MoreData)) break;
                // CopyRow reads the directory identity and descriptor during enumeration.
                // Do not publish any row from a page spanning a registry change.
                if (baseline != null && Stamp() != baseline) break;
                foreach (var row in result.Rows)
                {
                    if (row.Type != 0 || row.Name?.EndsWith('$') == true) continue;
                    if (string.IsNullOrWhiteSpace(row.Name) || string.IsNullOrWhiteSpace(row.Path))
                    {
                        complete = false;
                        continue;
                    }
                    if (!names.Add(row.Name) || items.Count >= 8192) return new(false, items);
                    var item = Describe(row);
                    remaining -= JsonSerializer.SerializeToUtf8Bytes(item).Length + 1;
                    if (remaining < 0) return new(false, items);
                    items.Add(item);
                }
                if (result.Status == 0) return new(complete && baseline != null && Stamp() == baseline, items);
                if (result.Rows.Count == 0 || !cursors.Add(result.Cursor)) break;
                cursor = result.Cursor;
            }
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or System.ComponentModel.Win32Exception
            or InvalidDataException) { /* Preserve only rows already materialized. */ }
        return new(false, items);

        WindowsShareGeneration? Stamp()
        {
            try { return generation() is { Valid: true } stamp ? stamp : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                or System.ComponentModel.Win32Exception) { return null; }
        }
    }

    internal static SmbWindowsItem Describe(WindowsShareRow row)
    {
        var permissions = new List<FileSharePermissionDto>();
        var state = SmbDaclState.Unreadable;
        string? digest = null;
        var denied = false;
        var inherited = false;
        if (row.Descriptor is { Length: > 0 and <= 65536 } bytes)
        {
            digest = Convert.ToHexString(SHA256.HashData(bytes));
            try
            {
                var descriptor = new RawSecurityDescriptor(bytes, 0);
                var acl = descriptor.DiscretionaryAcl;
                state = acl is null ? SmbDaclState.Absent : acl.Count == 0 ? SmbDaclState.Empty : SmbDaclState.Present;
                if (acl is not null)
                {
                    foreach (GenericAce ace in acl)
                    {
                        inherited |= ace.IsInherited;
                        denied |= ace is QualifiedAce { AceQualifier: AceQualifier.AccessDenied };
                        if (ace is CommonAce { AceQualifier: AceQualifier.AccessAllowed } allowed)
                            permissions.Add(new(allowed.SecurityIdentifier.Value,
                                (allowed.AccessMask & 2) != 0 ? FileShareAccess.ReadWrite : FileShareAccess.Read));
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException or OverflowException or IndexOutOfRangeException)
            {
                state = SmbDaclState.Unreadable;
                permissions.Clear();
                denied = inherited = false;
            }
        }
        // The allow-only projection does not establish effective access or authorize rewriting the descriptor.
        var share = new FileShareDto(row.Name!, row.Name!, row.Path!, row.Remark,
            permissions.Count > 0 && permissions.All(p => p.Access == FileShareAccess.Read), true,
            permissions.Any(p => p.Principal == "S-1-5-7"), permissions.OrderBy(p => p.Principal, StringComparer.Ordinal).ToArray(), false);
        // Compare the complete descriptor, including owner, group, control bits, ACE order and masks.
        // A readable or owned descriptor alone cannot authorize a round trip through the editor.
        var lossless = state == SmbDaclState.Present && !denied && !inherited && !share.GuestAllowed &&
            share.Permissions.Count is > 0 and <= 128 &&
            share.Permissions.Select(p => p.Principal).Distinct(StringComparer.Ordinal).Count() == share.Permissions.Count &&
            row.Descriptor!.AsSpan().SequenceEqual(WindowsSmbShareSecurity.CreateDescriptor(
                share.Permissions.Select(p => new SmbSharePermissionRequest(p.Principal, p.Access.ToString())).ToArray(),
                share.ReadOnly, false));
        return new(share, state, digest, denied, inherited, row.MaxUses, row.NativePermissions, lossless, row.DirectoryIdentity);
    }
}
