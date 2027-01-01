using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Stateless;
using static TestAssert;

internal static class BusinessRecoveryKeyChecks
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);
    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string existing, string link);

    internal static void Create(string path, byte[] key)
    {
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var acl = new FileSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.SetOwner(identity.User!);
            acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            using var stream = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None,
                4096, FileOptions.None, acl);
            stream.Write(key);
        }
        else
        {
            using var stream = new FileStream(path, new FileStreamOptions
            {
                Access = FileAccess.Write, Mode = FileMode.CreateNew, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
            stream.Write(key);
        }
    }

    internal static void ExposeTestKey(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var file = new FileInfo(path);
            var acl = file.GetAccessControl();
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(acl);
        }
        else File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
    }

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("rk-key-binding-");
        try
        {
            var dir = root.CreateSubdirectory("keys");
            var path = Path.Combine(dir.FullName, "operator.key");
            var key = RandomNumberGenerator.GetBytes(32);
            Create(path, key);
            var user = new User { Id = Guid.NewGuid(), Username = "owner", PlatformIdentity = "101",
                Platform = OperatingSystem.IsWindows() ? HostPlatformKind.Windows : HostPlatformKind.Linux };
            var subject = Guid.NewGuid().ToString();
            var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
            config["BusinessRecovery:HostId"] = Guid.NewGuid().ToString();
            var prefix = $"BusinessRecovery:Subjects:{user.Platform}:101:";
            config[prefix + "SubjectId"] = subject;
            config[prefix + "Username"] = user.Username;
            config[prefix + "KeyFile"] = path;
            using (var scope = BusinessRecovery.Open(config, user))
                Assert(scope != null && scope.Key.SequenceEqual(key), "Private recovery key refused.");
            void Refuse(string reason)
            {
                using var unexpected = BusinessRecovery.Open(config, user);
                Assert(unexpected == null, reason);
            }
            var other = $"BusinessRecovery:Subjects:{user.Platform}:102:SubjectId";
            config[other] = subject.ToUpperInvariant();
            Refuse("Ambiguous subject accepted.");
            config[other] = Guid.NewGuid().ToString();
            var alias = path + ".alias";
            Assert(OperatingSystem.IsWindows() ? CreateHardLinkW(alias, path, 0) : Link(path, alias) == 0,
                "Cannot prepare aliased key.");
            Refuse("Aliased key accepted.");
            File.Delete(alias);
            var pinned = new BusinessRecoveryKeyFile(dir.FullName);
            Directory.Move(dir.FullName, Path.Combine(root.FullName, "previous"));
            Directory.CreateDirectory(dir.FullName);
            Create(path, key);
            var refused = false;
            try { pinned.Read(path, new byte[32]); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { refused = true; }
            Assert(refused, "Replaced key directory accepted.");
            File.WriteAllBytes(path, new byte[31]);
            Refuse("Short key accepted.");
            File.WriteAllBytes(path, key);
            ExposeTestKey(path);
            Refuse("Shared recovery key accepted.");
            Console.WriteLine("PASS recovery key handle, hard link, directory replacement, permissions, length and duplicate subject.");
        }
        finally { root.Delete(true); }
    }
}
