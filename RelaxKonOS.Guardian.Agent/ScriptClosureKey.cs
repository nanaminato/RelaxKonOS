using System.Security.Cryptography;
using System.Text.Json;

namespace RelaxKonOS.Guardian.Agent;

// IPC secrets may rotate when the Agent is reinstalled. Only this private queue key
// certifies terminal transitions, including after the service has been deregistered.
internal sealed class ScriptClosureKey : IDisposable
{
    private readonly byte[] key = new byte[32];
    private readonly string path;
    private readonly (ulong Device, ulong Id) identity;

    internal ScriptClosureKey(string root, bool create)
    {
        path = Path.Combine(root, "script-claims.key");
        try
        {
            if (create)
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var output = new FileStream(path, options);
                RandomNumberGenerator.Fill(key);
                output.Write(key);
                output.Flush(true);
            }
            identity = WorkloadJournal.JournalIdentity(path);
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (WorkloadJournal.JournalIdentity(path, input.SafeFileHandle) != identity || input.Length != key.Length ||
                OperatingSystem.IsLinux() && File.GetUnixFileMode(input.SafeFileHandle) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
                throw new InvalidDataException();
            input.ReadExactly(key);
            if (key.AsSpan().IndexOfAnyExcept((byte)0) < 0) throw new InvalidDataException();
            CheckIdentity();
        }
        catch { Dispose(); throw; }
    }

    internal void CheckIdentity()
    {
        if (identity != WorkloadJournal.JournalIdentity(path)) throw new InvalidDataException();
    }

    internal byte[] Binding(Guid queue) => HMACSHA256.HashData(key, queue.ToByteArray());

    internal byte[] Proof(Guid queue, string id, byte[] signature, string executor, string boot, byte[] admission, string state) =>
        HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "guardian.script.closure.v1", queue, id, signature, executor, boot, admission, state
        }));

    public void Dispose() => CryptographicOperations.ZeroMemory(key);
}
