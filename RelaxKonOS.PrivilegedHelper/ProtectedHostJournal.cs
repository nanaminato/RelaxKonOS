using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// The domain string and record name are authenticated along with the contents.
internal class ProtectedHostJournal : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private const int Limit = 6 * 1024 * 1024;
    private readonly string context;
    protected readonly string root;
    private readonly Action verifyRoot;
    private readonly Action<string>? verifyFile;
    private readonly AesGcm cipher;
    private readonly Action<string, byte[]> createNew;

    internal ProtectedHostJournal(string context, string root, ReadOnlySpan<byte> key, Action verifyRoot, Action<string>? verifyFile = null,
        Action<string, byte[]>? createNew = null)
    {
        if (key.Length != 32) throw new ArgumentException(nameof(key));
        this.context = context;
        this.root = root;
        this.verifyRoot = verifyRoot;
        this.verifyFile = verifyFile;
        this.createNew = createNew ?? CreateNew;
        cipher = new(key, 16);
    }

    public void Dispose() => cipher.Dispose();
    private byte[] Context(string name) => Encoding.ASCII.GetBytes(context + name);
    protected void Sync()
    {
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(root);
        verifyRoot();
    }

    internal void Create<T>(string name, T value)
    {
        verifyRoot();
        var plain = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        try
        {
            if (plain.Length > Limit) throw new IOException();
            var bytes = new byte[28 + plain.Length];
            RandomNumberGenerator.Fill(bytes.AsSpan(0, 12));
            cipher.Encrypt(bytes.AsSpan(0, 12), plain, bytes.AsSpan(28), bytes.AsSpan(12, 16), Context(name));
            createNew(Path.Combine(root, name), bytes);
            Sync();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal T? Read<T>(string name) where T : class
    {
        verifyRoot();
        var path = Path.Combine(root, name);
        FileStream file;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            verifyFile?.Invoke(path);
            file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException) { verifyRoot(); return null; }
        using (file)
        {
            if (file.Length is <= 28 or > Limit + 28) throw new IOException();
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new IOException();
            var plain = new byte[bytes.Length - 28];
            try
            {
                cipher.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain, Context(name));
                verifyRoot();
                return JsonSerializer.Deserialize<T>(plain, Json) ?? throw new IOException();
            }
            catch (Exception e) when (e is CryptographicException or JsonException) { throw new IOException(); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    private static void CreateNew(string path, byte[] bytes)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(path, options);
        file.Write(bytes);
        file.Flush(true);
    }

    internal static byte[] LoadKey(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Symlink host journal key");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != 32) throw new IOException("Corrupt host journal key");
        var key = new byte[32];
        try
        {
            file.ReadExactly(key);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    internal static byte[] LoadOrCreateKey(string path, Action<string, byte[]>? createNew = null)
    {
        if (File.Exists(path)) return LoadKey(path);
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("Missing host journal key in an existing recovery directory");
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            (createNew ?? CreateNew)(path, key);
            if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }
}
