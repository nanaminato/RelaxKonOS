using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.SystemMonitor;

namespace RelaxKonOS.App.ProxyManager;

public sealed partial class ProxyManagerViewModel
{
    [RelayCommand(CanExecute = nameof(CanCreateProfile))]
    private async Task CreateProfileAsync()
    {
        var name = ProfileName.Trim();
        try
        {
            IsBusy = true;
            var profile = await _repository.CreateProfileAsync(name, Overview?.EngineId ?? "mihomo", _lifetime.Token);
            Profiles.Add(profile);
            RaiseSummaryProperties();
            ProfileName = string.Empty;
            StatusText = Message("proxy.status.profile_created", profile.Name);
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    public bool ShowEmptySubscriptions => Overview is not null && Subscriptions.Count == 0 && !IsBusy;
    private bool CanUpdateSubscriptions => CanManage && Subscriptions.Count > 0;

    [RelayCommand(CanExecute = nameof(CanUpdateSubscriptions))]
    private Task UpdateAllSubscriptionsAsync() => QueueAsync(() => _repository.RefreshAllSubscriptionsAsync(_lifetime.Token));

    [RelayCommand(CanExecute = nameof(CanViewRuntimeSubscription))]
    private async Task ViewRuntimeSubscriptionsAsync()
    {
        var active = ActiveSubscription;
        if (active is null) { StatusText = Message("proxy.status.subscription_none"); return; }
        try
        {
            IsBusy = true;
            var content = await _repository.GetSubscriptionContentAsync(active.Id, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            RuntimeSubscriptionText = content.Content;
            StatusText = Message("proxy.status.runtime_subscriptions_shown");
            if (ShowRuntimeSubscriptionWindowAsync is not null) await ShowRuntimeSubscriptionWindowAsync();
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { RuntimeSubscriptionText = ""; IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanActivateSubscription))]
    private async Task ActivateSubscriptionAsync(ProxySubscriptionDto? subscription)
    {
        if (subscription is null || !CanActivateSubscription(subscription)) return;
        await QueueAsync(() => _repository.ActivateSubscriptionAsync(subscription.Id, _lifetime.Token));
    }

    [RelayCommand(CanExecute = nameof(CanImportSubscription))]
    private async Task ImportSubscriptionAsync()
    {
        if (!CanImportSubscription) return;
        var draft = SubscriptionLink;
        try
        {
            IsBusy = true;
            var downloadRoute = ProxySubscriptionDownloadRoute.Direct;
            var options = await _repository.GetSubscriptionDownloadOptionsAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            if (options.SystemProxyAvailable && RequestSystemProxySubscriptionDownloadAsync is not null &&
                await RequestSystemProxySubscriptionDownloadAsync())
                downloadRoute = ProxySubscriptionDownloadRoute.SystemProxy;
            if (_lifetime.IsCancellationRequested) return;
            var subscription = await _repository.ImportSubscriptionAsync(new ImportProxySubscriptionRequest(draft.Trim(), DownloadRoute: downloadRoute), _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            var index = Subscriptions.ToList().FindIndex(item => item.Id == subscription.Id);
            if (index >= 0) Subscriptions[index] = subscription;
            else Subscriptions.Add(subscription);
            if (SubscriptionLink == draft) SubscriptionLink = string.Empty;
            RaiseSummaryProperties();
            StatusText = Message("proxy.status.subscription_imported");
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManageProfile))]
    private async Task ActivateProfileAsync()
    {
        var profile = SelectedProfile!;
        try
        {
            IsBusy = true;
            var activated = await _repository.ActivateProfileAsync(profile.Id, _lifetime.Token);
            Overview = Overview is null ? null : Overview with { ActiveProfile = activated };
            for (var index = 0; index < Profiles.Count; index++) Profiles[index] = Profiles[index] with { IsActive = Profiles[index].Id == activated.Id };
            SelectedProfile = activated;
            StatusText = Message("proxy.status.profile_activated", activated.Name);
            RaiseSummaryProperties();
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

}
