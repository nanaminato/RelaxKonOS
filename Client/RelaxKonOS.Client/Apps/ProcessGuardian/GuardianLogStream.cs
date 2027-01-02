using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Client.Apps.ProcessGuardian;

internal static class GuardianLogStream
{
    private static bool IsDenied([NotNullWhen(true)] Exception? error) =>
        error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };

    private static UnauthorizedAccessException Denied(Exception error) =>
        new("Guardian log access was denied.", error);

    private sealed class ReconnectPolicy(Action<Exception> denied) : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context)
        {
            // SignalR otherwise reports exhausted retries as cancellation, losing
            // the HTTP denial needed to clear a previously authorized window.
            if (IsDenied(context.RetryReason))
            {
                denied(context.RetryReason);
                return null;
            }
            return context.PreviousRetryCount switch
            {
                0 => TimeSpan.Zero,
                1 => TimeSpan.FromSeconds(2),
                2 => TimeSpan.FromSeconds(10),
                3 => TimeSpan.FromSeconds(30),
                _ => null,
            };
        }
    }

    public static async IAsyncEnumerable<IReadOnlyList<GuardianLogEntryDto>> WatchAsync(
        IAuthSession session, string id, Func<bool> isCurrent,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (session.EffectiveBaseUrl is not { } baseUrl || session.Tokens is null || !isCurrent())
            yield break;

        var url = new Uri(new Uri(baseUrl), RelaxKonOsEndpoints.GuardianLogsHubPath.TrimStart('/'));
        bool ConnectionIsCurrent() => isCurrent() && session.EffectiveBaseUrl == baseUrl;
        var revoked = 0;
        bool CanReceive() => Volatile.Read(ref revoked) == 0 && !cancellationToken.IsCancellationRequested && ConnectionIsCurrent();
        var snapshots = Channel.CreateBounded<IReadOnlyList<GuardianLogEntryDto>>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

        await using var connection = new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                ServerCertificateTrust.ConfigureSignalR(options, url);
                options.AccessTokenProvider = async () =>
                {
                    if (!CanReceive()) return null;
                    // Stop waiting for this stream without interrupting a shared
                    // session refresh that may already have rotated its token.
                    var token = await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1))
                        .WaitAsync(cancellationToken);
                    return CanReceive() ? token : null;
                };
            })
            .WithAutomaticReconnect(new ReconnectPolicy(error => snapshots.Writer.TryComplete(Denied(error))))
            .Build();

        // A push may arrive after the Hub registered us but before the
        // earlier Subscribe result. Serialize the comparison and publication.
        var publication = new object();
        long pushes = 0;
        void Publish(IReadOnlyList<GuardianLogEntryDto> snapshot)
        {
            if (!CanReceive()) return;
            lock (publication)
            {
                pushes++;
                snapshots.Writer.TryWrite(snapshot);
            }
        }

        async Task SubscribeAsync()
        {
            if (!CanReceive()) return;
            long observed;
            lock (publication) observed = pushes;
            var initial = await connection.InvokeAsync<IReadOnlyList<GuardianLogEntryDto>>(
                GuardianLogsHubMethods.Subscribe, id, cancellationToken);
            if (!CanReceive()) return;
            lock (publication)
            {
                if (observed == pushes) snapshots.Writer.TryWrite(initial);
            }
        }

        using var subscription = connection.On<string, IReadOnlyList<GuardianLogEntryDto>>(
            GuardianLogsHubEvents.OnLogSnapshot, (workload, logs) =>
            {
                if (workload == id) Publish(logs);
            });
        using var accessEnded = connection.On<string>(GuardianLogsHubEvents.OnLogAccessEnded, workload =>
        {
            if (workload != id || !ConnectionIsCurrent()) return;
            Interlocked.Exchange(ref revoked, 1);
            snapshots.Writer.TryComplete(new UnauthorizedAccessException("Guardian log access ended."));
        });
        connection.Reconnected += async _ =>
        {
            try { await SubscribeAsync(); }
            catch (Exception error) { snapshots.Writer.TryComplete(error); }
        };
        connection.Closed += error =>
        {
            snapshots.Writer.TryComplete(error);
            return Task.CompletedTask;
        };

        void SessionChanged(object? sender, AuthSessionStateChangedEventArgs args)
        {
            if (!ConnectionIsCurrent()) snapshots.Writer.TryComplete();
        }

        session.StateChanged += SessionChanged;
        try
        {
            if (!CanReceive()) yield break;
            try
            {
                await connection.StartAsync(cancellationToken);
                await SubscribeAsync();
            }
            catch (Microsoft.AspNetCore.SignalR.HubException error) when (Volatile.Read(ref revoked) != 0)
            {
                throw Denied(error);
            }
            catch (HttpRequestException error) when (IsDenied(error))
            {
                throw Denied(error);
            }
            await foreach (var snapshot in snapshots.Reader.ReadAllAsync(cancellationToken))
            {
                if (Volatile.Read(ref revoked) != 0) throw new UnauthorizedAccessException("Guardian log access ended.");
                if (!CanReceive()) yield break;
                yield return snapshot;
            }
        }
        finally { session.StateChanged -= SessionChanged; }
    }
}
