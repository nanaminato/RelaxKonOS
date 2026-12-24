using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.App.WebServers;

public sealed record NativeInstanceChoice(string Reference, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class NativeSitesViewModel
{
    [ObservableProperty] private IReadOnlyList<NativeInstanceChoice> _instances = [];
    [ObservableProperty] private NativeInstanceChoice? _selectedInstance;
    [ObservableProperty] private string _inventoryMessage = "";
    private bool _discovering;
    private bool _useInventory;
    private Observation<WebServerInstanceItem>? _inventory;

    private void SetInstances(Observation<WebServerInstanceItem>? inventory, string? selected)
    {
        _discovering = true;
        try
        {
            _inventory = inventory;
            InventoryMessage = inventory?.Summary.Outcome switch
            {
                ObservationOutcome.Complete => inventory.Items.Count == 0 ? Text("none") : "",
                ObservationOutcome.Partial => Text("partial"),
                ObservationOutcome.Unsupported => Text("unsupported"),
                ObservationOutcome.Unavailable => Text("unavailable"),
                _ => ""
            };
            Instances = inventory?.Items.Select((item, index) => new NativeInstanceChoice(item.InstanceRef,
                $"Nginx {index + 1} · {Text(item.ProcessState switch
                {
                    WebServerProcessState.Running => "running",
                    WebServerProcessState.Stopped => "stopped",
                    _ => "unknown"
                })}")).ToArray() ?? [];
            SelectedInstance = Instances.FirstOrDefault(i => i.Reference == selected) ?? Instances.FirstOrDefault();
        }
        finally { _discovering = false; }
    }

    partial void OnSelectedInstanceChanged(NativeInstanceChoice? value)
    {
        if (!_discovering) _ = SelectAsync(value?.Reference);
    }

    public async Task DiscoverAsync()
    {
        if (_disposed || !canRead()) { Clear(); return; }
        if (Editor is { Locked: true }) return;
        _useInventory = true;
        var selected = _instance;
        ResetSelection();
        SetInstances(null, null);
        using var request = new CancellationTokenSource();
        _pending = request;
        IsLoading = true;
        Message = Text("loading");
        try
        {
            var inventory = await api.ListInstancesAsync(request.Token);
            if (_pending != request || _disposed) return;
            if (!canRead()) { Clear(); return; }
            SetInstances(inventory, selected);
            _pending = null;
            await SelectAsync(SelectedInstance?.Reference);
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            if (_pending == request && canRead()) Message = Text("unavailable");
            else if (_pending == request) Clear();
        }
        finally
        {
            if (_pending == request) { _pending = null; IsLoading = false; }
        }
    }
}
