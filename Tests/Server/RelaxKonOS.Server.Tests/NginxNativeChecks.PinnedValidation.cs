using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Privileged;

internal static partial class NginxNativeChecks
{
    // No user-supplied configuration or arbitrary executable is accepted. Both prefixes
    // belong to the test and contain only generated, standalone HTTP configurations.
    private sealed class PinnedValidation(string executable, byte[] digest, DirectoryInfo root)
    {
        private int _validated, _isolated;

        internal static async Task<PinnedValidation> CreateAsync(string path, DirectoryInfo root, string executable)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > 64 * 1024 * 1024) throw new InvalidDataException();
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
            var pin = WindowsManagedRuntimeDefaults.NginxReleases.SingleOrDefault(p => p.Sha256 == hash)
                ?? throw new InvalidDataException("The archive is not pinned by this repository.");
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entry = archive.Entries.Single(e => e.FullName == $"nginx-{pin.Version}/nginx.exe");
            if (entry.Length is <= 0 or > 64 * 1024 * 1024) throw new InvalidDataException();
            using var image = new MemoryStream();
            await using (var input = entry.Open()) await input.CopyToAsync(image);
            var bytes = image.ToArray();
            await using (var output = new FileStream(executable, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await output.WriteAsync(bytes);
            root.CreateSubdirectory("logs");
            root.CreateSubdirectory("temp");
            Console.WriteLine($"Pinned nginx/{pin.Version} archive SHA-256 {hash}");
            return new(executable, SHA256.HashData(bytes), root);
        }

        internal async Task<bool> ValidateAsync(ReadOnlyMemory<byte>? candidate, CancellationToken ct)
        {
            var prefix = root;
            if (candidate.HasValue)
            {
                prefix = root.CreateSubdirectory("validation-" + Guid.NewGuid().ToString("N"));
                prefix.CreateSubdirectory("logs");
                prefix.CreateSubdirectory("temp");
                var conf = prefix.CreateSubdirectory("conf");
                await File.WriteAllBytesAsync(Path.Combine(conf.FullName, "nginx.conf"), candidate.Value.ToArray(), ct);
            }
            using var pinned = File.OpenRead(executable);
            var actual = await SHA256.HashDataAsync(pinned, ct);
            if (!CryptographicOperations.FixedTimeEquals(digest, actual))
                throw new InvalidDataException("Test executable changed.");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = prefix.FullName,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            start.Environment.Clear();
            start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var argument in new[] { "-t", "-p", prefix.FullName.Replace('\\', '/') + "/", "-c", "conf/nginx.conf", "-e", "stderr" })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start test validator.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                await output;
                var diagnostic = await errors;
                if (process.ExitCode != 0 || !diagnostic.Contains("test is successful", StringComparison.Ordinal)) return false;
                if (candidate.HasValue) _isolated++;
                else _validated++;
                return true;
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    await process.WaitForExitAsync();
                }
            }
        }

        internal void VerifyCounts()
        {
            TestAssert.Assert(_isolated == 4 && _validated == 5, "Missing full-entry validation before or after switching.");
            Console.WriteLine($"PASS nginx -t: {_isolated} isolated candidates, {_validated} disk entries including compensation.");
        }
    }
}
