using System.Security.Cryptography;
using System.Text.Json;

namespace RelaxKonOS.Server.Tunnels;

internal enum FrpcOwner { LinuxSystemd, WindowsComponent, ServerChild }

// Private evidence from a trusted adapter, never deserialized from a client.
// ServiceGeneration refers to the service invocation or the retained child handle.
// Never use a saved profile id, a PID or a previous Connected flag as an owner proof.
internal sealed record FrpcSample(FrpcOwner Owner, string Service, string ServiceGeneration,
    int Pid, long ProcessStart, string ExecutableIdentity, string ConfigIdentity, string ConfigRevision,
    string ConfigPath, IReadOnlyList<string> Arguments, bool BinaryVerified, bool OwnerVerified)
{
    public override string ToString() => "Private frpc sample";
}

internal sealed record FrpcRunningInstance(FrpcOwner Owner, string InstanceRef, string Revision)
{
    internal bool StopsWithServer => Owner == FrpcOwner.ServerChild;
}

// The adapter must authorize a single target before sampling and again before returning.
// The scope key is derived by the server per subject, host, device, session and grant generation.
internal static class FrpcInstanceEvidence
{
    internal static FrpcRunningInstance? Resolve(FrpcSample before, FrpcSample after, ReadOnlySpan<byte> scopeKey)
    {
        if (scopeKey.Length != 32 || !Valid(before) || !Valid(after) ||
            before with { Arguments = after.Arguments } != after) return null;

        var identity = Convert.ToHexString(HMACSHA256.HashData(scopeKey, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "frpc/instance/v1", after.Owner, after.Service, after.ServiceGeneration,
            after.Pid, after.ProcessStart, after.ExecutableIdentity, after.ConfigIdentity, after.ConfigPath
        })));
        var revision = Convert.ToHexString(HMACSHA256.HashData(scopeKey, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "frpc/config/v1", identity, after.ConfigRevision
        })));
        return new(after.Owner, identity, revision);
    }

    private static bool Valid(FrpcSample sample) =>
        Enum.IsDefined(sample.Owner) && sample.BinaryVerified && sample.OwnerVerified &&
        sample.Pid > 0 && sample.ProcessStart > 0 && ValidText(sample.Service) &&
        ValidText(sample.ServiceGeneration) && ValidText(sample.ExecutableIdentity) &&
        ValidText(sample.ConfigIdentity) && ValidText(sample.ConfigPath) &&
        sample.ConfigRevision is { Length: 64 } && sample.ConfigRevision.All(char.IsAsciiHexDigitUpper) &&
        sample.Arguments is ["-c", var path] && path == sample.ConfigPath;

    private static bool ValidText(string value) =>
        value is { Length: <= 4096 } && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
}
