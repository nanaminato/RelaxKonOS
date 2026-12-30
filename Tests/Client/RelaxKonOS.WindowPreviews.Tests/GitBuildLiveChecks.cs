using RelaxKonOS.App.Git;
using RelaxKonOS.App.Git.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Git;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Git;

internal static class GitBuildLiveChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.git");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerGitRead);
        permissions.Granted.Add(AppPermissions.ServerGitManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"git-{Guid.NewGuid():N}.json"));
        IServerGit client = new ServerGitCapability(app, permissions, new ExternalServerConnection(memory.Capture(session)),
            new RemoteGitClient(http, session), ct);
        var vm = new GitClientViewModel(client, key => key switch
        {
            "git.history.confirmBuild" => "{0} {1} {2} {3} {4}",
            "git.build.confirm" => "{0} {1} {2}",
            _ => key
        });
        var picker = new GitProjectPickerView(vm);
        await vm.LoadBuildCredentialsCommand.ExecuteAsync(null);
        await vm.LoadBuildHistoryCommand.ExecuteAsync(null);
        if (vm.BuildCredentials is not [{ Name: "fixture" } credential] || vm.RecentBuilds is not [var row]) return 71;
        var operation = await client.GetBuildOperationAsync(row.Id, ct);
        if (operation is not { RepositoryUrl: "https://github.com/example/project.git", Reference: "refs/heads/main",
                State: "cancelled", Logs: ["fixture-output"] } || operation.CommitSha != new string('a', 40)) return 72;
        var reviewed = false;
        var displayed = false;
        vm.BuildUninstallLifetime = ct;
        vm.CanManageBuildUninstall = () => !ct.IsCancellationRequested;
        vm.PickBuildUninstallAsync = (items, current) =>
            Task.FromResult(current() && items.Length == 2 ? items.Reverse().ToArray() : null);
        vm.ConfirmBuildUninstallAsync = (rows, current) =>
        {
            reviewed = current() && rows.Length == 2 && rows[0].Contains(operation.Id.ToString()) &&
                rows[1].Contains(credential.Id.ToString()) && rows.All(r => !r.Contains("fixture-output"));
            return Task.FromResult(reviewed);
        };
        vm.ShowBuildUninstallAsync = (grants, current) =>
        {
            displayed = current() && grants.Length == 2 && grants[0].Target == new GitBuildUninstallTarget("git.history", operation.Id) &&
                grants[1].Target == new GitBuildUninstallTarget("git.credentials", credential.Id) &&
                grants.All(g => GitApiRoutes.IsBuildAuthorization(g.AuthorizationId));
            return Task.CompletedTask;
        };
        await vm.PrepareBuildUninstallCommand.ExecuteAsync(null);
        if (!reviewed || !displayed || vm.BuildUninstallMessage != "git.uninstall_closed" ||
            (await client.ListBuildHistoryAsync(ct)).Single().Id != operation.Id ||
            (await client.ListBuildCredentialsAsync(ct)).Single().Id != credential.Id) return 76;

        var count = 0;
        vm.ShowConfirmAsync = message =>
        {
            var prefix = count == 0 ? $"fixture {credential.Id} " :
                $"{operation.Id} {operation.RepositoryUrl} {operation.Reference} {operation.CommitSha} ";
            var matches = count < 2 && message.StartsWith(prefix, StringComparison.Ordinal) &&
                GitApiRoutes.IsBuildRemovalPlan(message[prefix.Length..]);
            if (matches) count++;
            return Task.FromResult(matches);
        };
        await vm.RemoveBuildCredentialCommand.ExecuteAsync(credential);
        if (vm.BuildCredentials.Count != 0 || vm.BuildCredentialMessage != "git.build.removed") return 73;
        vm.SelectedBuild = row;
        await vm.RemoveBuildHistoryCommand.ExecuteAsync(null);
        if (count != 2 || vm.RecentBuilds.Count != 0 || vm.BuildHistoryMessage != "git.history.removedBuild") return 74;
        vm.BuildCredentialMessage = vm.BuildHistoryMessage = "";
        await vm.LookupBuildReceiptCommand.ExecuteAsync(null);
        await vm.LookupHistoryReceiptCommand.ExecuteAsync(null);
        if (vm.BuildCredentialMessage != "git.build.removed" || vm.BuildHistoryMessage != "git.history.removedBuild" ||
            vm.HistoryReceiptPlan == vm.BuildReceiptPlan || (await client.ListBuildCredentialsAsync(ct)).Count != 0 ||
            (await client.ListBuildHistoryAsync(ct)).Count != 0) return 75;
        GC.KeepAlive(picker);
        Console.WriteLine("PASS Desktop Git picker revoked two grants before online removal and checked separate receipts");
        return 0;
    }
}
