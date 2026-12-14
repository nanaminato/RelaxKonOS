using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public enum ComponentCenterPage { All, Installed, Updates, Workloads, Tasks, Sources, ServerModules }
public sealed record ComponentCenterNavigationItem(ComponentCenterPage Page) : IComponentCenterPageItem
{
    string IComponentCenterPageItem.Label => Label.Resolve();
    public LocalizedStatus Label => LocalizedStatus.Key("component_center.page." + Page);
}

/// <summary>Selection aggregates local draft intents, independently of host installation status.</summary>
public partial class ComponentTreeNode : ObservableObject, IComponentCenterTreeItem, IComponentTaskSelection
{
    string IComponentTaskSelection.Label => Label.Resolve();
    string IComponentCenterTreeItem.Label => Label.Resolve();
    string IComponentCenterTreeItem.Status => Status.Resolve();
    string IComponentCenterTreeItem.Requirement => Requirement.Resolve();
    IReadOnlyList<IComponentCenterTreeItem> IComponentCenterTreeItem.VisibleChildren => VisibleChildren;

    private bool _synchronizing;
    public string Id { get; }
    public string? ComponentId { get; }
    public string? WorkloadId { get; }
    public LocalizedStatus Label { get; }
    public bool IsOptional { get; }
    public LocalizedStatus Requirement => LocalizedStatus.Key(IsOptional ? "component_center.optional" : "component_center.required");
    public bool ShowRequirement { get; }
    public ObservableCollection<ComponentTreeNode> Children { get; } = [];
    public ObservableCollection<ComponentTreeNode> VisibleChildren { get; } = [];
    public bool IsGroup => Children.Count != 0;
    public Action<ComponentTreeNode, bool>? SelectionRequested { get; set; }
    [ObservableProperty] private bool? _isChecked = false;
    [ObservableProperty] private LocalizedStatus _status = LocalizedStatus.Literal("");
    [ObservableProperty] private string _version = "";
    [ObservableProperty] private bool _canSelect = true;
    /// <summary>Component rows carry the measured state; category and workload rows stay plain.</summary>
    [ObservableProperty] private bool _showStatus;
    [ObservableProperty] private bool _showVersion;
    /// <summary>Exactly one tone is visible, so the badge never mixes two host facts.</summary>
    [ObservableProperty] private bool _statusOk;
    [ObservableProperty] private bool _statusWarning;
    [ObservableProperty] private bool _statusDanger;
    [ObservableProperty] private bool _statusIdle = true;
    /// <summary>True only while a verified catalog release is newer than the measured version.</summary>
    [ObservableProperty] private bool _hasUpdate;
    public ComponentTreeNode(string id, LocalizedStatus label, string? componentId = null,
        string? workloadId = null, bool optional = false, bool showRequirement = false)
    { Id = id; Label = label; ComponentId = componentId; WorkloadId = workloadId; IsOptional = optional; ShowRequirement = showRequirement; }
    partial void OnIsCheckedChanged(bool? value)
    {
        if (!_synchronizing) SelectionRequested?.Invoke(this, value != false);
    }
    public IEnumerable<ComponentTreeNode> DescendantsAndSelf() => new[] { this }.Concat(Children.SelectMany(child => child.DescendantsAndSelf()));
    public IEnumerable<ComponentTreeNode> VisibleDescendantsAndSelf() => new[] { this }.Concat(VisibleChildren.SelectMany(child => child.VisibleDescendantsAndSelf()));
    public void SynchronizeSelection(IReadOnlySet<string> selected)
    {
        foreach (var child in Children) child.SynchronizeSelection(selected);
        _synchronizing = true;
        IsChecked = ComponentId is { } id ? selected.Contains(id)
            : Children.Count == 0 || Children.All(child => child.IsChecked == false) ? false
            : Children.All(child => child.IsChecked == true) ? true : null;
        _synchronizing = false;
    }
    /// <summary>Sets one tone at a time so a stale tone cannot survive a state change.</summary>
    public void SetTone(ComponentStatusTone tone)
    {
        StatusOk = tone == ComponentStatusTone.Ok;
        StatusWarning = tone == ComponentStatusTone.Warning;
        StatusDanger = tone == ComponentStatusTone.Danger;
        StatusIdle = tone == ComponentStatusTone.Idle;
    }
    public bool Filter(IComponentCenterSearchState search, Func<ComponentTreeNode, bool> eligible) =>
        FilterPath(search, eligible, "", "");

    private bool FilterPath(IComponentCenterSearchState search, Func<ComponentTreeNode, bool> eligible,
        string parentLabels, string parentIds)
    {
        if (ComponentId is not null)
            return eligible(this) && (string.IsNullOrWhiteSpace(search.Text) ||
                search.Matches(parentLabels + Label.Resolve(), parentIds + Id, ComponentId));

        // Match one path at a time so siblings never contribute terms to each other.
        var labels = parentLabels + Label.Resolve() + " ";
        var ids = parentIds + Id + " ";
        var visible = Children.Where(child => child.FilterPath(search, eligible, labels, ids)).ToArray();
        if (!VisibleChildren.SequenceEqual(visible)) { VisibleChildren.Clear(); foreach (var child in visible) VisibleChildren.Add(child); }
        return visible.Length > 0;
    }
}

/// <summary>Presentation tone only. It never decides whether an action is allowed.</summary>
public enum ComponentStatusTone { Idle, Ok, Warning, Danger }
