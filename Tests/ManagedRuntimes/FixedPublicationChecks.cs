using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.ProxyServer;
using Attempt = RelaxKonOS.PrivilegedHelper.SingBoxOperations.FixedPublication;
using Outcome = RelaxKonOS.Protocol.ProxyServer.ProxyServerPublicationOutcome;

internal static class FixedPublicationChecks
{
    internal static void Run()
    {
        static void Check(bool satisfied)
        {
            if (!satisfied) throw new InvalidOperationException("Unexpected fixed sing-box publication evidence.");
        }

        var id = Guid.NewGuid();
        string candidate = new('B', 64), previous = new('A', 64), other = new('C', 64);
        var path = Path.Combine(Path.GetTempPath(), $"fixed-publication-{Guid.NewGuid():N}.json");
        var status = new ProxyServerStatus(true, true, false, false, "fixed", null, false, null);
        var first = new Attempt(id, candidate, null, null, false, Outcome.InFlight);
        var retained = first with { PreviousFileHash = previous };
        var active = retained with { PreviousHash = previous, WasRunning = true };
        try
        {
            Check(SingBoxOperations.ReadPublication(path) == null);
            using (File.Open(path, FileMode.CreateNew)) { }
            foreach (var attempt in new[] { first, retained, active })
            {
                foreach (var outcome in Enum.GetValues<Outcome>())
                {
                    var record = attempt with { Outcome = outcome };
                    File.WriteAllText(path, JsonSerializer.Serialize(record));
                    var copy = SingBoxOperations.ReadPublication(path)!;
                    Check(copy == record && copy.Receipt().PreviousHash == attempt.PreviousHash);
                    var committed = outcome == Outcome.Committed;
                    var file = committed ? candidate : attempt.PreviousFileHash;
                    var observed = status with { ConfigurationHash = committed ? candidate : attempt.PreviousHash };
                    Check(copy.Matches(id, observed, file) == (outcome != Outcome.InFlight));
                    Check(!copy.Matches(Guid.NewGuid(), observed, file) && !copy.Matches(id, observed, other));
                    Check(!copy.Matches(id, observed with { ConfigurationHash = other }, file));
                    Check(!copy.Matches(id, observed with { RecoveryRequired = true }, file));
                    Check(!copy.Matches(id, observed with { Installed = false }, file));
                    Check(!copy.Matches(id, observed with { ProblemCode = "drift" }, file));
                    Check(copy.CanRestore(candidate, attempt.PreviousFileHash, candidate) == (outcome == Outcome.InFlight));
                }
                Check(attempt.CanRestore(attempt.PreviousFileHash, attempt.PreviousFileHash, attempt.PreviousHash));
                Check(!attempt.CanRestore(other, attempt.PreviousFileHash, attempt.PreviousHash));
                Check(!attempt.CanRestore(candidate, other, attempt.PreviousHash));
                Check(!attempt.CanRestore(candidate, attempt.PreviousFileHash, other));
            }
            Console.WriteLine("PASS fixed publication receipts bind operation, outcome, published identity and retained file independently");
            foreach (var invalid in new[] { "{}", "null", new string('X', 4097),
                JsonSerializer.Serialize(first with { OperationId = Guid.Empty }),
                JsonSerializer.Serialize(first with { CandidateHash = "short" }),
                JsonSerializer.Serialize(first with { WasRunning = true }),
                JsonSerializer.Serialize(active with { PreviousFileHash = other }),
                JsonSerializer.Serialize(first with { Outcome = (Outcome)55 }) })
            {
                File.WriteAllText(path, invalid);
                try { SingBoxOperations.ReadPublication(path); throw new InvalidOperationException("Invalid receipt accepted."); }
                catch (Exception ex) when (ex is InvalidDataException or JsonException) { }
            }
            Console.WriteLine("PASS fixed publication rejects malformed, inconsistent and unknown evidence");
        }
        finally { File.Delete(path); }
    }
}
