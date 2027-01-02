using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.ImageMirrors;

namespace RelaxKonOS.App.Docker;

/// <summary>Docker Hub mirror selection belongs beside image pulls, not among desktop settings.</summary>
public sealed partial class DockerImageMirrorsViewModel(IServerDockerImageMirrors client, DockerText text) : ObservableObject
{
    public ObservableCollection<DockerImageMirrorItemViewModel> Mirrors { get; } = [];
    public DockerText Labels => new(text.Get);
    public Func<string, Task<bool>>? ConfirmRemovalAsync { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd), nameof(CanEdit))]
    private bool _listUnavailable;
    public bool CanEdit => !IsLoading && !ListUnavailable;
    public bool CanAdd => CanEdit && !string.IsNullOrWhiteSpace(NewName) && !string.IsNullOrWhiteSpace(NewEndpoint);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    private string _newName = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    private string _newEndpoint = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd), nameof(CanEdit))]
    private bool _isLoading;
    [ObservableProperty] private string _statusText = string.Empty;
    public bool HasStatus => StatusText.Length > 0;
    [ObservableProperty] private string _addFeedback = string.Empty;

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Labels));
        foreach (var item in Mirrors) item.RefreshLocalization();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusText = AddFeedback = string.Empty;
        try { await ReloadAsync(); }
        catch (Exception exception) { ListUnavailable = true; StatusText = text.Format("docker.mirrors.load_failed", text.Error(exception)); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (!CanAdd) return;
        StatusText = AddFeedback = string.Empty;
        var endpoint = NewEndpoint.Trim();
        var address = endpoint.Contains("://", StringComparison.Ordinal) ? endpoint : $"https://{endpoint}";
        if (address.Length > 255 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
        {
            AddFeedback = text.Get("docker.mirrors.invalid_host");
            return;
        }
        var name = NewName;
        var originalEndpoint = NewEndpoint;
        IsLoading = true;
        try
        {
            var saved = await client.CreateAsync(new CreateImageMirrorRequest(name.Trim(), endpoint));
            Mirrors.Add(new DockerImageMirrorItemViewModel(saved, text));
            if (saved.IsSelected) SetSelected(saved.Id);
            if (NewName == name && NewEndpoint == originalEndpoint) NewName = NewEndpoint = string.Empty;
            AddFeedback = text.Get("docker.mirrors.added");
        }
        catch (Exception exception) { AddFeedback = text.Format("docker.mirrors.save_failed", text.Error(exception)); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task SelectAsync(DockerImageMirrorItemViewModel? mirror)
    {
        if (mirror is null || mirror.IsSelected || !CanEdit || !Mirrors.Contains(mirror)) return;
        AddFeedback = string.Empty;
        IsLoading = true;
        try
        {
            await client.SelectAsync(mirror.IsDefault ? null : mirror.Id);
            foreach (var item in Mirrors) item.IsSelected = item.Id == mirror.Id;
            StatusText = mirror.IsDefault ? text.Get("docker.mirrors.default_selected")
                : text.Format("docker.mirrors.selected", mirror.Name);
        }
        catch (Exception exception)
        {
            try { await ReloadAsync(); }
            catch (Exception) { ListUnavailable = true; }
            StatusText = text.Format("docker.mirrors.select_failed", text.Error(exception));
        }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task RemoveAsync(DockerImageMirrorItemViewModel? mirror)
    {
        if (mirror is null || mirror.IsDefault || !CanEdit || !Mirrors.Contains(mirror) || ConfirmRemovalAsync is null) return;
        AddFeedback = string.Empty;
        IsLoading = true;
        try
        {
            var message = text.Format(mirror.IsSelected ? "docker.mirrors.remove_active" : "docker.mirrors.remove",
                mirror.Name, mirror.Endpoint);
            if (!await ConfirmRemovalAsync(message)) return;
            await client.DeleteAsync(mirror.Id);
            Mirrors.Remove(mirror);
            if (mirror.IsSelected) SetSelected(Guid.Empty);
            StatusText = text.Get("docker.mirrors.removed");
        }
        catch (Exception exception) { StatusText = text.Format("docker.mirrors.remove_failed", text.Error(exception)); }
        finally { IsLoading = false; }
    }

    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    private async Task ReloadAsync()
    {
        var mirrors = await client.ListAsync();
        ListUnavailable = false;
        Mirrors.Clear();
        foreach (var mirror in mirrors) Mirrors.Add(new DockerImageMirrorItemViewModel(mirror, text));
    }

    private void SetSelected(Guid id)
    {
        foreach (var item in Mirrors) item.IsSelected = item.Id == id;
    }
}

public sealed partial class DockerImageMirrorItemViewModel(ImageMirrorDto mirror, DockerText text) : ObservableObject
{
    public DockerText Labels => new(text.Get);
    internal void RefreshLocalization() => OnPropertyChanged(nameof(Labels));
    public Guid Id { get; } = mirror.Id;
    public string Name { get; } = mirror.Name;
    public string Endpoint { get; } = mirror.Endpoint;
    public bool IsDefault => Id == Guid.Empty;
    public bool CanRemove => !IsDefault;
    [ObservableProperty] private bool _isSelected = mirror.IsSelected;
}
