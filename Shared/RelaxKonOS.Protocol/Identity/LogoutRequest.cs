using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Identity;

/// <summary>登出请求。终止当前登录，拒绝其访问令牌和刷新令牌，包括已轮换的令牌。</summary>
public sealed record LogoutRequest(
    [property: JsonPropertyName("refreshToken")] string? RefreshToken);
