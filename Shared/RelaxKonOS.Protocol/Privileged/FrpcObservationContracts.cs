using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.Protocol.Privileged;

public enum FrpcServiceOwner { LinuxSystemd = 1, WindowsComponent = 2 }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcServiceQuery([property: JsonRequired] Guid Target,
    [property: JsonRequired] FrpcServiceOwner Owner, [property: JsonRequired] byte[] Context,
    [property: JsonRequired] string? ExpectedRef) : IJsonOnDeserialized
{
    public override string ToString() => "Scoped frpc query";
    internal static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
    public void OnDeserialized()
    {
        if (Target == Guid.Empty || !Enum.IsDefined(Owner) || Context is not { Length: 32 } ||
            !Context.AsSpan().ContainsAnyExcept((byte)0) || ExpectedRef != null && !Digest(ExpectedRef))
            throw new JsonException();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcProxy([property: JsonRequired] string Name, [property: JsonRequired] TunnelProtocol Protocol,
    [property: JsonRequired] int LocalPort, [property: JsonRequired] int? RemotePort);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcConfiguration([property: JsonRequired] string ServerRef, [property: JsonRequired] int ServerPort,
    [property: JsonRequired] bool TokenDeclared, [property: JsonRequired] IReadOnlyList<FrpcProxy> Proxies,
    [property: JsonRequired] bool WriterLayout, [property: JsonRequired] TunnelTlsMode TlsMode) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (!Enum.IsDefined(TlsMode) || !FrpcServiceQuery.Digest(ServerRef) || ServerPort is < 1 or > 65535 ||
            Proxies is not { Count: <= 512 }) throw new JsonException();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var proxy in Proxies)
            if (proxy?.Name is not { Length: > 0 and <= 128 } ||
                !proxy.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') || !names.Add(proxy.Name) ||
                !Enum.IsDefined(proxy.Protocol) || proxy.LocalPort is < 1 or > 65535 ||
                (proxy.Protocol is TunnelProtocol.Tcp or TunnelProtocol.Udp
                    ? proxy.RemotePort is not (>= 1 and <= 65535) : proxy.RemotePort != null))
                throw new JsonException();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcServiceReceipt([property: JsonRequired] Guid OperationId, [property: JsonRequired] Guid Target,
    [property: JsonRequired] FrpcServiceOwner Owner, [property: JsonRequired] string InstanceRef,
    [property: JsonRequired] string Revision, [property: JsonRequired] FrpcConfiguration? Configuration,
    [property: JsonRequired] bool PublicationConfigured) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (OperationId == Guid.Empty || Target == Guid.Empty || !Enum.IsDefined(Owner) ||
            !FrpcServiceQuery.Digest(InstanceRef) || !FrpcServiceQuery.Digest(Revision)) throw new JsonException();
        Configuration?.OnDeserialized();
    }
}

public enum FrpcServiceOutcome { Reconcile, Ready, Conflict, Verified, Restored }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcServiceChange(FrpcServiceQuery Query, string Revision, string CandidateHash,
    string AppliedIdentity, int LocalPort, DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcPublicationCommand(Guid Target, string Scope, FrpcServiceChange? Change) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (Target == Guid.Empty || !FrpcServiceQuery.Digest(Scope)) throw new JsonException();
        if (Change == null) return;
        if (Change.Query is not { Owner: FrpcServiceOwner.LinuxSystemd, ExpectedRef: not null } query ||
            query.Target != Target || !FrpcServiceQuery.Digest(Change.Revision) ||
            !FrpcServiceQuery.Digest(Change.CandidateHash) || !FrpcServiceQuery.Digest(Change.AppliedIdentity) ||
            Change.LocalPort is < 1024 or > 65535 || Change.ExpiresAt == default)
            throw new JsonException();
        query.OnDeserialized();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcServicePublicationReceipt([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid Target, [property: JsonRequired] FrpcServiceOutcome Outcome);
