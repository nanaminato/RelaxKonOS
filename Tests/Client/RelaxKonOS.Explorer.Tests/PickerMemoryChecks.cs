using System.Reflection;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Services;

internal static class PickerMemoryChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var client = DispatchProxy.Create<IExplorerClient, ExplorerFake>();
        var fake = (ExplorerFake)(object)client;
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(), _ => { }))
        {
            await picker.LoadRootAsync();
            picker.SearchText = "no-such-drive";
            check(picker.PickerStatusText == "explorer.status.drives_ready: 0", "Drive count follows the picker search.");
            picker.SearchText = "";
            check(fake.DriveReads == 1 && picker.Entries.Count == 1, "The picker shares one drive read between the tree and initial listing.");
            await picker.RefreshCommand.ExecuteAsync(null);
            check(fake.DriveReads == 2, "Explicit refresh fetches a fresh drive listing.");
        }
        fake.HomePath = "/denied";
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(ExplorerPickerMode.SelectFolder),
            _ => { }, initialDirectory: "/denied"))
        {
            var reads = fake.DirectoryReads;
            await picker.LoadRootAsync();
            check(fake.DirectoryReads == reads + 1 && picker.AddressbarPath is null && picker.Entries.Count == 1,
                "An unavailable initial folder matching Home is tried only once before showing drives.");
        }
        fake.HomePath = "/previous-home";
        fake.Pending = new();
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(), _ => { }, initialDirectory: "/slow"))
        {
            var scope = "first";
            picker.FileListCacheScope = () => scope;
            var reads = fake.DirectoryReads;
            var loading = picker.LoadRootAsync();
            scope = "second";
            fake.Pending.SetException(new IOException("Disconnected"));
            await loading;
            check(fake.DirectoryReads == reads + 1 && picker.Entries.Count == 0,
                "A changed connection stops the previous picker from restoring Home or cached drives.");
        }
        fake.Pending = null;
        fake.HomePath = null;
        var memory = new PickerMemory();
        memory.Values["open:OpenFile"] = "/remembered";
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(), _ => { }, usageMemory: memory, memoryPurpose: "open"))
        {
            await picker.LoadRootAsync();
            check(picker.AddressbarPath == "/remembered", "Remote picker restores its remembered directory.");
            await picker.NavigateToAsync("/another");
            picker.CancelPickerCommand.Execute(null);
            check(memory.Values["open:OpenFile"] == "/remembered", "Browsing and cancelling do not overwrite the remembered directory.");
        }
        fake.ProtectedDirectory = "/remembered";
        var prompts = 0;
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(), _ => { }, usageMemory: memory, memoryPurpose: "open"))
        {
            picker.RequestFileElevationAsync = (_, _) => { prompts++; return Task.FromResult(false); };
            await picker.LoadRootAsync();
            check(picker.AddressbarPath != "/remembered" && prompts == 0, "A protected remembered directory falls back without prompting for elevation.");
        }
        fake.ProtectedDirectory = null;
        fake.Denied = "/remembered";
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(), _ => { }, usageMemory: memory, memoryPurpose: "open"))
        {
            await picker.LoadRootAsync();
            check(picker.AddressbarPath != "/remembered", "An unavailable remote directory falls back to an accessible location.");
        }
        fake.Denied = null;
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(), _ => { }, usageMemory: memory, memoryPurpose: "open", initialDirectory: "/explicit"))
        {
            await picker.LoadRootAsync();
            check(picker.AddressbarPath == "/explicit", "An explicit remote start directory overrides memory.");
        }
        string? selected = null;
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(ExplorerPickerMode.SaveFile), paths => selected = paths[0], usageMemory: memory, memoryPurpose: "save"))
        {
            await picker.LoadRootAsync();
            await picker.NavigateToAsync("/destination");
            picker.PickerEntryName = "new.txt";
            await picker.ConfirmPickerCommand.ExecuteAsync(null);
            check(selected == "/destination/new.txt" && memory.Values["save:SaveFile"] == "/destination", "Confirmed remote save remembers its parent directory.");
        }
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(ExplorerPickerMode.SelectFolder), paths => selected = paths[0], usageMemory: memory, memoryPurpose: "folder"))
        {
            await picker.LoadRootAsync();
            await picker.NavigateToAsync("/chosen-folder");
            check(picker.PickerStatusText == $"explorer.picker.folder_count: {picker.Entries.Count}",
                "Folder-only selection never reports hidden files.");
            await picker.ConfirmPickerCommand.ExecuteAsync(null);
            check(memory.Values["folder:SelectFolder"] == selected, "Confirmed remote folder selection remembers the selected folder.");
        }
        using (var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(ExplorerPickerMode.SaveFile), _ => throw new Exception("Expired selection returned"), usageMemory: memory, memoryPurpose: "expired"))
        {
            await picker.NavigateToAsync("/destination");
            picker.PickerEntryName = "new.txt";
            memory.IsCurrent = false;
            await picker.ConfirmPickerCommand.ExecuteAsync(null);
            check(!memory.Values.ContainsKey("expired:SaveFile"), "An expired remote selection cannot update memory or return a path.");
        }
    }
    private sealed class PickerMemory : IUsageMemoryScope
    {
        public bool IsCurrent { get; set; } = true;
        public Dictionary<string, string> Values = new();
        public string? Directory(string purpose, bool remote) => Values.GetValueOrDefault(purpose);
        public void RememberDirectory(string purpose, bool remote, string? directory)
        {
            if (IsCurrent && directory is not null) Values[purpose] = directory;
        }
    }
}
