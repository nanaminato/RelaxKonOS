using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer.Native;

internal enum NginxEvidenceKind { Service, StoppedService, MasterProcess, ManagedLayout, AuthorizedEntry }

// Argument vectors come only from trusted host sources. Do not split shell command lines here.
// Origin is a verified service/launch identity shared by related observations, not an executable path.
internal sealed record NginxLaunch(NginxEvidenceKind Kind, string Origin, string Generation,
    string Executable, string? WorkingDirectory, string? DefaultPrefix, string? DefaultConfig,
    IReadOnlyList<string> Arguments);

internal sealed record NginxInstance(string Stamp, string? Prefix, string Entry,
    IReadOnlyList<NginxLaunch> Evidence, bool Diverged)
{
    internal WebServerProcessState ProcessState
    {
        get
        {
            if (Diverged) return WebServerProcessState.Unknown;
            return Evidence.Where(e => e.Kind is NginxEvidenceKind.MasterProcess or NginxEvidenceKind.StoppedService)
                .Select(e => e.Kind).ToArray() switch
            {
                [NginxEvidenceKind.MasterProcess] => WebServerProcessState.Running,
                [NginxEvidenceKind.StoppedService] => WebServerProcessState.Stopped,
                _ => WebServerProcessState.Unknown
            };
        }
    }
}

internal static class NginxLaunchResolver
{
    internal static IReadOnlyList<NginxInstance> Resolve(string host, IEnumerable<NginxLaunch> launches,
        Func<string, string> identifyExecutable, Func<string, string> identifyEntry, ISet<string> issues, CancellationToken ct)
    {
        var candidates = new List<(string Key, string? Prefix, string Entry, NginxLaunch Launch)>();
        var count = 0;
        foreach (var launch in launches)
        {
            ct.ThrowIfCancellationRequested();
            if (++count > 256) { issues.Add("nginx.instance_budget"); break; }
            try
            {
                var (prefix, entry, global, errorLog) = ResolveOptions(launch, ct);
                if (prefix == null) issues.Add("nginx.prefix_unresolved");
                if (string.IsNullOrEmpty(host) || string.IsNullOrWhiteSpace(launch.Origin)
                    || string.IsNullOrWhiteSpace(launch.Generation) || !Path.IsPathFullyQualified(launch.Executable))
                    throw new InvalidDataException();
                var exe = identifyExecutable(launch.Executable);
                var config = identifyEntry(entry);
                if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(config)) throw new IOException();
                var key = Hash([host, launch.Origin, exe, prefix ?? "", entry, config, global, errorLog]);
                candidates.Add((key, prefix, entry, launch));
            }
            catch (UnauthorizedAccessException) { issues.Add("nginx.launch_denied"); }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or NotSupportedException)
            {
                issues.Add("nginx.launch_unresolved");
            }
        }

        var instances = new List<NginxInstance>();
        foreach (var origin in candidates.GroupBy(c => c.Launch.Origin, StringComparer.Ordinal))
        {
            var groups = origin.GroupBy(c => c.Key, StringComparer.Ordinal).ToArray();
            var diverged = groups.Length > 1 || origin.Select(c => c.Launch)
                .Where(l => l.Kind is NginxEvidenceKind.MasterProcess or NginxEvidenceKind.StoppedService)
                .DistinctBy(l => (l.Kind, l.Generation)).Skip(1).Any();
            if (diverged) issues.Add("nginx.launch_diverged");
            foreach (var group in groups)
            {
                var first = group.First();
                var evidence = group.Select(c => c.Launch).DistinctBy(l => (l.Kind, l.Generation))
                    .OrderBy(l => l.Kind).ThenBy(l => l.Generation, StringComparer.Ordinal).ToArray();
                var generations = evidence.Select(l => $"{l.Kind}:{l.Generation}");
                instances.Add(new(Hash([group.Key, .. generations]), first.Prefix, first.Entry, evidence, diverged));
            }
        }
        return instances;
    }

    private static string Hash(string[] fields) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields)));

    internal static (string? Prefix, string Entry, string Global, string ErrorLog) ResolveOptions(NginxLaunch launch, CancellationToken ct)
    {
        var args = launch.Arguments;
        if (args.Count > 32) throw new InvalidDataException();
        var options = new Dictionary<char, string>();
        for (var index = 0; index < args.Count; index++)
        {
            var option = args[index];
            if (option.Length < 2 || option[0] != '-' || option[1] is not ('p' or 'c' or 'g' or 'e'))
                throw new InvalidDataException();
            var value = option.Length > 2 ? option[2..] : ++index < args.Count ? args[index] : "";
            if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Contains('\0')
                || !options.TryAdd(option[1], value)) throw new InvalidDataException();
        }

        var rawPrefix = options.GetValueOrDefault('p') ?? launch.DefaultPrefix;
        var prefix = rawPrefix == null ? null : Absolute(rawPrefix, launch.WorkingDirectory);
        var entry = Absolute(options.GetValueOrDefault('c') ?? launch.DefaultConfig, prefix);
        var global = options.GetValueOrDefault('g') ?? "";
        if (global.Length > 0)
        {
            var syntax = NginxSyntax.Parse(Encoding.UTF8.GetBytes(global), ct);
            if (syntax.Directives.Any(d => d.Block != null || d.Name.Value is not ("daemon" or "master_process")
                || d.Arguments is not [{ Value: "on" or "off" }])) throw new InvalidDataException();
        }
        var log = options.GetValueOrDefault('e') ?? "";
        if (log is not ("" or "stderr")) log = Absolute(log, prefix);
        return (prefix == null ? null : Path.TrimEndingDirectorySeparator(prefix), entry, global, log);
    }

    private static string Absolute(string? value, string? relativeTo)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || value.IndexOfAny(['$', '%', '~']) >= 0)
            throw new InvalidDataException();
        if (Path.IsPathFullyQualified(value)) return Path.GetFullPath(value);
        if (Path.IsPathRooted(value) || relativeTo == null || !Path.IsPathFullyQualified(relativeTo)) throw new InvalidDataException();
        return Path.GetFullPath(value, relativeTo);
    }
}
