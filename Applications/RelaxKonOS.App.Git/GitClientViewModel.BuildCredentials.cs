using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientViewModel
{
    public ObservableCollection<GitBuildCredentialDto> BuildCredentials { get; } = [];
    [ObservableProperty] private bool _buildCredentialsBusy;
    [ObservableProperty] private string _buildCredentialMessage = "";
    [ObservableProperty] private string _buildReceiptPlan = "";

    [RelayCommand]
    private async Task LoadBuildCredentialsAsync()
    {
        if (BuildCredentialsBusy) return;
        BuildCredentialsBusy = true;
        BuildCredentials.Clear();
        try
        {
            var entries = await client.ListBuildCredentialsAsync();
            foreach (var entry in entries) BuildCredentials.Add(entry);
            BuildCredentialMessage = entries.Count == 0 ? localize("git.build.empty") : "";
        }
        catch (Exception) { BuildCredentialMessage = localize("git.build.unavailable"); }
        finally { BuildCredentialsBusy = false; }
    }

    [RelayCommand]
    private async Task RemoveBuildCredentialAsync(GitBuildCredentialDto? item)
    {
        if (BuildCredentialsBusy || item is null || !BuildCredentials.Contains(item) ||
            item.Id == Guid.Empty || ShowConfirmAsync is not { } confirm) return;
        BuildCredentialsBusy = true;
        BuildCredentialMessage = "";
        var submitted = false;
        try
        {
            var review = await client.ReviewBuildCredentialRemovalAsync(item.Id);
            if (review.CredentialId != item.Id || review.DataId != GitCredentialRemovalReview.Target ||
                !GitApiRoutes.IsBuildCredentialRemovalPlan(review.PlanId) || string.IsNullOrWhiteSpace(review.Proof) ||
                review.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                BuildCredentialMessage = localize("git.build.invalidReview");
                return;
            }
            if (!await confirm(FormatLabel("git.build.confirm", item.Name, item.Id, review.PlanId))) return;
            if (review.ExpiresAt <= DateTimeOffset.UtcNow || !BuildCredentials.Contains(item))
            {
                BuildCredentialMessage = localize("git.build.invalidReview");
                return;
            }

            BuildReceiptPlan = review.PlanId;
            submitted = true;
            var receipt = await client.ApplyBuildCredentialRemovalAsync(
                new(review, GitCredentialRemovalReview.Target, item.Id));
            ShowBuildReceipt(receipt, review.PlanId, item.Id);
        }
        catch (Exception)
        {
            BuildCredentialMessage = localize(submitted ? "git.build.unknown" : "git.build.unavailable");
        }
        finally { BuildCredentialsBusy = false; }
    }

    [RelayCommand]
    private async Task LookupBuildReceiptAsync()
    {
        if (BuildCredentialsBusy) return;
        var plan = BuildReceiptPlan.Trim();
        if (!GitApiRoutes.IsBuildCredentialRemovalPlan(plan))
        {
            BuildCredentialMessage = localize("git.build.invalidPlan");
            return;
        }
        BuildCredentialsBusy = true;
        try { ShowBuildReceipt(await client.GetBuildCredentialRemovalReceiptAsync(plan), plan, null); }
        catch (Exception) { BuildCredentialMessage = localize("git.build.unknown"); }
        finally { BuildCredentialsBusy = false; }
    }

    private void ShowBuildReceipt(GitCredentialRemovalReceipt? receipt, string plan, Guid? expected)
    {
        if (receipt is null || receipt.PlanId != plan || receipt.DataId != GitCredentialRemovalReview.Target ||
            receipt.CredentialId == Guid.Empty || expected.HasValue && receipt.CredentialId != expected)
        {
            BuildCredentialMessage = localize("git.build.unknown");
            return;
        }
        if (BuildCredentials.FirstOrDefault(x => x.Id == receipt.CredentialId) is { } removed)
            BuildCredentials.Remove(removed);
        BuildCredentialMessage = FormatLabel("git.build.removed", receipt.CredentialId, plan);
    }
}
