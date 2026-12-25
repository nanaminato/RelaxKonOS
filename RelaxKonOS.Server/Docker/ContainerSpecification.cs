using System.Globalization;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// The standalone editor never passes CLI flags, inherits host variables or creates named
// volumes as a side effect. Application deployment has a separate trusted engine contract.
internal sealed class ContainerSpecification
{
    private readonly Dictionary<string, List<object>> ports = new();
    private readonly HashSet<string> destinations = new();
    private readonly List<object> mounts = [];
    private readonly Dictionary<string, string> labels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> logging = new();
    internal HashSet<string> Volumes { get; } = new(StringComparer.Ordinal);
    internal string Network { get; private init; } = "bridge";

    private static bool Name(string? name) =>
        name is { Length: > 0 and <= 128 } && char.IsAsciiLetterOrDigit(name[0]) &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-') &&
        !DockerApplicationResourcePolicy.IsReservedName(name);

    internal static ContainerSpecification? Parse(DockerContainerCreateRequest? request)
    {
        if (request is not { Arguments.Count: <= 64 } || !Name(request.Name) ||
            request.Name.Length == 64 && request.Name.All(char.IsAsciiHexDigit) ||
            !DockerImageRemoval.FullId(request.Image) && DockerPullTarget.Parse(request.Image) == null ||
            request.Arguments.Any(s => !Value(s)) ||
            request.Ports is { Count: > 32 } || request.Environment is { Count: > 64 } ||
            request.Mounts is { Count: > 32 } || request.Labels is { Count: > 32 } ||
            request.RestartPolicy is not (null or "" or "no" or "unless-stopped" or "always" or "on-failure"))
            return null;
        var spec = new ContainerSpecification
        {
            Network = request.Network is null or "" or "default" ? "bridge" : request.Network
        };
        if (!Name(spec.Network) || spec.Network is "host" or "ingress" or "docker_gwbridge" ||
            spec.Network == "none" && request.Ports is { Count: > 0 } ||
            !(request.Ports ?? []).All(spec.AddPort) || !(request.Mounts ?? []).All(spec.AddMount))
            return null;

        var variables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in request.Environment ?? [])
        {
            if (!Value(pair) || pair.IndexOf('=') <= 0) return null;
            var key = pair[..pair.IndexOf('=')];
            if (char.IsAsciiDigit(key[0]) || !key.All(c => c == '_' || char.IsAsciiLetterOrDigit(c)) ||
                !variables.Add(key)) return null;
        }
        foreach (var pair in request.Labels ?? [])
        {
            if (!Value(pair) || pair.IndexOf('=') <= 0) return null;
            var key = pair[..pair.IndexOf('=')];
            if (!Name(key) || DockerApplicationResourcePolicy.IsOwnedLabel(key) ||
                !spec.labels.TryAdd(key, pair[(key.Length + 1)..])) return null;
        }
        var r = request.Resources;
        if (r is { CpuCores: { } cpu } && (!double.IsFinite(cpu) || cpu is < 0.001 or > 1024) ||
            r is { MemoryBytes: < 6291456 or > 1L << 42 } || r is { PidsLimit: <= 0 or > 1048576 } ||
            r?.LogDriver is not (null or "" or "json-file" or "local" or "none" or "journald") ||
            r?.LogOptions is { Count: > 0 } && r.LogDriver is not ("local" or "json-file")) return null;
        foreach (var pair in r?.LogOptions ?? [])
        {
            if (pair is not { Length: <= 20 } || pair.Split('=') is not [var key, var value] ||
                key is not ("max-size" or "max-file") || value.Length == 0 ||
                !Positive(key == "max-size" && value[^1] is 'k' or 'm' or 'g' ? value[..^1] : value) ||
                !spec.logging.TryAdd(key, value)) return null;
        }
        return spec;
    }

    private static bool Value(string? value) => value is { Length: <= 4096 } && !value.Any(char.IsControl);
    private static bool Positive(string value) => value.All(char.IsAsciiDigit) && value.Length > 0 && value[0] != '0' &&
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    private bool AddPort(string line)
    {
        if (line is not { Length: >= 3 and <= 40 }) return false;
        var parts = line.Split('/');
        if (parts.Length > 2 || parts.Length == 2 && parts[1] is not ("tcp" or "udp")) return false;
        var pair = parts[0].Split(':');
        if (pair.Length is < 2 or > 3 || pair.Length == 3 && pair[0] is not ("127.0.0.1" or "0.0.0.0") ||
            !Positive(pair[^2]) || !Positive(pair[^1]) || !ushort.TryParse(pair[^2], out _) ||
            !ushort.TryParse(pair[^1], out _)) return false;
        var containerPort = pair[^1] + "/" + (parts.Length == 2 ? parts[1] : "tcp");
        if (!ports.TryGetValue(containerPort, out var bindings)) ports[containerPort] = bindings = [];
        var binding = new { HostIp = pair.Length == 3 ? pair[0] : "", HostPort = pair[^2] };
        if (bindings.Contains(binding)) return false;
        bindings.Add(binding);
        return true;
    }

    private bool AddMount(string line)
    {
        if (line is not { Length: >= 2 and <= 512 } || line.Any(char.IsControl)) return false;
        var parts = line.Split(':');
        if (parts.Length > 3 || parts.Length == 3 && parts[2] is not ("ro" or "rw")) return false;
        var source = parts.Length == 1 ? "" : parts[0];
        var target = parts.Length == 1 ? parts[0] : parts[1];
        if (parts.Length > 1 && !VolumeSnapshot.Valid(new(source, "local", "remove")) ||
            !target.StartsWith('/') || target.Contains('\\') || target[1..].Split('/').Any(s => s is "" or "." or "..") ||
            !destinations.Add(target)) return false;
        if (source.Length != 0) Volumes.Add(source);
        mounts.Add(new { Type = "volume", Source = source, Target = target, ReadOnly = parts.Length == 3 && parts[2] == "ro" });
        return true;
    }

    internal object Body(DockerContainerCreateRequest request, string imageId, string networkId)
    {
        var r = request.Resources;
        return new
        {
            Image = imageId, Cmd = request.Arguments, Env = request.Environment, Labels = labels,
            ExposedPorts = ports.ToDictionary(item => item.Key, _ => new { }),
            HostConfig = new
            {
                NetworkMode = Network is "none" or "bridge" ? Network : networkId,
                RestartPolicy = new { Name = request.RestartPolicy is null or "" ? "no" : request.RestartPolicy },
                PortBindings = ports, Mounts = mounts,
                NanoCpus = (long)Math.Round((r?.CpuCores ?? 0) * 1_000_000_000),
                Memory = r?.MemoryBytes, PidsLimit = r?.PidsLimit,
                LogConfig = new { Type = r?.LogDriver ?? "", Config = logging }
            }
        };
    }
}
