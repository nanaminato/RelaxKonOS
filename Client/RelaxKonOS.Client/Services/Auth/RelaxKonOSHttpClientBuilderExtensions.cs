using Microsoft.Extensions.DependencyInjection;

namespace RelaxKonOS.Client.Services.Auth;

/// <summary>Registers the shared protected-request token lifecycle on a typed server client.</summary>
public static class RelaxKonOsHttpClientBuilderExtensions
{
    public static IHttpClientBuilder AddRelaxKonOsAuthentication(this IHttpClientBuilder builder)
        => builder.AddHttpMessageHandler<AuthenticatedHttpHandler>();
}
