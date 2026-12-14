using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Protocol.Settings;

namespace RelaxKonOS.App.Settings.Views;

public static class EnvironmentVariableEditor
{
    public static Control Create(EnvironmentVariable? existing, bool windows, Func<string, string> labels,
        Func<Task<string?>> browseFolder, Action cancelEdit, Action<EnvironmentMutation> complete)
    {
        var name = new TextBox
        {
            Text = existing?.Name ?? "",
            MaxLength = EnvironmentValidation.MaximumNameLength,
            IsReadOnly = existing is not null,
        };
        var isPath = existing?.Name.Equals("PATH", StringComparison.OrdinalIgnoreCase) == true;
        var initialValue = existing is { Masked: false } ? existing.RawValue ?? "" : "";
        var value = new TextBox
        {
            Text = initialValue,
            AcceptsReturn = false,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxLength = EnvironmentValidation.MaximumValueLength,
            MinHeight = 32,
        };
        var pathEditor = new EnvironmentPathEditor(initialValue, isPath, windows ? ";" : ":");
        var pathEntry = new TextBox { MaxLength = EnvironmentValidation.MaximumValueLength };
        var pathList = new ListBox { ItemsSource = pathEditor.Entries, MinHeight = 80, SelectionMode = SelectionMode.Single };
        pathList.Classes.Add("windows-path-editor");
        pathList.Bind(SelectingItemsControl.SelectedItemProperty,
            new Binding(nameof(EnvironmentPathEditor.SelectedEntry)) { Source = pathEditor, Mode = BindingMode.TwoWay });
        pathEditor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(EnvironmentPathEditor.SelectedEntry) && pathEditor.SelectedEntry is { } entry)
                pathList.ScrollIntoView(entry);
        };
        pathList.ItemTemplate = new FuncDataTemplate<EnvironmentPathEntry>((_, _) =>
        {
            var text = new TextBlock { Margin = new Thickness(8, 4), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            text.Bind(TextBlock.TextProperty, new Binding(nameof(EnvironmentPathEntry.Value))
            {
                Converter = new Avalonia.Data.Converters.FuncValueConverter<string, string>(item =>
                    string.IsNullOrEmpty(item) ? labels("settings.environment.path_empty") : item)
            });
            text.Bind(ToolTip.TipProperty, new Binding(nameof(TextBlock.Text)) { Source = text });
            return text;
        });
        // This dialog is hosted in its own window, so its selected state needs a local style.
        pathList.Styles.Add(new Style(selector => selector.Is<ListBoxItem>().Class(":selected"))
        {
            Setters =
            {
                new Setter(ListBoxItem.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SelectionBackgroundBrush")),
                new Setter(ListBoxItem.BorderBrushProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("FocusBorderBrush")),
                new Setter(ListBoxItem.BorderThicknessProperty, new Thickness(1)),
            },
        });
        pathEntry.Bind(TextBox.TextProperty,
            new Binding("SelectedEntry.Value") { Source = pathEditor, Mode = BindingMode.TwoWay });
        pathEntry.Bind(Control.IsEnabledProperty,
            new Binding(nameof(EnvironmentPathEditor.HasSelection)) { Source = pathEditor });
        var pathButtons = new WrapPanel
        {
            Width = 118, ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(0, 4, 0, 0),
        };
        Button AddPathButton(string key, Action action)
        {
            var button = new Button { Content = labels(key), Width = 118 };
            button.Click += (_, _) => action();
            pathButtons.Children.Add(button);
            return button;
        }
        AddPathButton("common.new", () => { pathEditor.Add(); pathEntry.Focus(); });
        var edit = AddPathButton("settings.environment.edit", () => { if (pathEditor.HasSelection) pathEntry.Focus(); });
        var remove = AddPathButton("common.delete", pathEditor.RemoveSelected);
        var up = AddPathButton("settings.environment.path_up", () =>
        {
            pathEditor.MoveSelected(-1);
            if (pathEditor.SelectedEntry is { } entry) pathList.ScrollIntoView(entry);
        });
        var down = AddPathButton("settings.environment.path_down", () =>
        {
            pathEditor.MoveSelected(1);
            if (pathEditor.SelectedEntry is { } entry) pathList.ScrollIntoView(entry);
        });
        var browse = new Button { Content = labels("settings.environment.browse"), IsEnabled = !isPath };
        if (isPath)
            browse.Bind(Control.IsEnabledProperty,
                new Binding(nameof(EnvironmentPathEditor.HasSelection)) { Source = pathEditor });
        browse.Click += async (_, _) =>
        {
            var selected = await browseFolder();
            if (string.IsNullOrWhiteSpace(selected)) return;
            if (isPath && pathEditor.SelectedEntry is { } entry) entry.Value = selected;
            else value.Text = selected;
        };
        var locate = new Button { Content = labels("settings.environment.path_find_invalid"), IsVisible = false };
        locate.Click += (_, _) =>
        {
            if (pathEditor.InvalidEntry is not { } invalid) return;
            pathEditor.SelectedEntry = invalid;
            pathEntry.Focus();
            pathEntry.SelectAll();
        };
        var cancel = new Button { Content = labels("common.cancel"), MinWidth = 88 };
        cancel.Click += (_, _) => cancelEdit();
        var save = new Button { Content = labels(windows ? "common.save" : "settings.environment.set"), MinWidth = 88 };
        var hint = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 12 };
        Avalonia.Automation.AutomationProperties.SetLiveSetting(hint, Avalonia.Automation.AutomationLiveSetting.Polite);
        Avalonia.Automation.AutomationProperties.SetName(name, labels("settings.environment.name"));
        Avalonia.Automation.AutomationProperties.SetName(value, labels("settings.environment.value"));
        var heading = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var valueLabel = labels(isPath ? "settings.environment.path_entries" : "settings.environment.value");
        heading.Text = valueLabel;
        void UpdateHint()
        {
            if (isPath)
            {
                var index = pathEditor.SelectedEntry is { } selected ? pathEditor.Entries.IndexOf(selected) : -1;
                heading.Text = index < 0 ? valueLabel : $"{valueLabel}  {index + 1} / {pathEditor.Entries.Count}";
                Avalonia.Automation.AutomationProperties.SetName(pathEntry,
                    index < 0 ? labels("settings.environment.path_entry") : heading.Text);
                edit.IsEnabled = remove.IsEnabled = index >= 0;
                up.IsEnabled = index > 0;
                down.IsEnabled = index >= 0 && index < pathEditor.Entries.Count - 1;
                var error = pathEditor.ErrorKey;
                locate.IsVisible = pathEditor.InvalidEntry is { } invalid && invalid != pathEditor.SelectedEntry;
                save.IsEnabled = error == null;
                var message = error ?? (existing?.Masked == true ? "settings.environment.masked"
                    : pathEditor.Entries.Count == 0 || pathEditor.Entries.Any(entry => entry.Value.Length == 0)
                        ? "settings.environment.path_current_directory" : null);
                hint.Text = message == null ? "" : labels(message);
                hint.IsVisible = message != null;
                Avalonia.Automation.AutomationProperties.SetHelpText(pathEntry, hint.Text);
                return;
            }
            var valid = EnvironmentValidation.IsValidName(name.Text?.Trim(), windows);
            save.IsEnabled = valid;
            var problem = valid || string.IsNullOrEmpty(name.Text) ? ""
                : string.IsNullOrWhiteSpace(name.Text) ? labels("settings.workspace_environment.invalid_name")
                : labels(windows ? "settings.environment.windows_name" : "settings.environment.linux_name");
            Avalonia.Automation.AutomationProperties.SetHelpText(name, problem);
            hint.Text = problem.Length > 0 ? problem
                : existing?.Masked == true ? labels("settings.environment.masked")
                : valid && !isPath && string.IsNullOrEmpty(value.Text) ? labels("settings.environment.edit_hint") : "";
            hint.IsVisible = hint.Text.Length > 0;
        }
        if (isPath)
        {
            pathEditor.Changed += UpdateHint;
            pathEditor.PropertyChanged += (_, _) => UpdateHint();
        }
        name.TextChanged += (_, _) => UpdateHint();
        value.TextChanged += (_, _) => UpdateHint();
        UpdateHint();
        save.Click += (_, _) =>
        {
            var variableName = name.Text?.Trim() ?? "";
            var variableValue = isPath ? pathEditor.JoinedValue : value.Text ?? "";
            if ((isPath && pathEditor.ErrorKey != null) || !EnvironmentValidation.IsValidName(variableName, windows)
                || variableValue.Length > EnvironmentValidation.MaximumValueLength)
                return;
            complete(new EnvironmentMutation(variableName, EnvironmentMutationKind.Set, variableValue,
                existing?.ValueKind ?? EnvironmentValueKind.String));
        };
        var content = new Grid
        {
            Margin = new Thickness(20, 0, 20, 12), RowSpacing = 10,
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
        };
        content.Children.Add(heading);
        if (isPath)
        {
            var pathEditorLayout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            pathEditorLayout.Children.Add(pathList);
            Grid.SetColumn(pathButtons, 1);
            pathEditorLayout.Children.Add(pathButtons);
            pathEditorLayout.SizeChanged += (_, args) =>
            {
                var narrow = args.NewSize.Width < 420;
                pathEditorLayout.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,Auto");
                pathEditorLayout.RowDefinitions = new RowDefinitions(narrow ? "*,Auto" : "*");
                Grid.SetColumn(pathButtons, narrow ? 0 : 1);
                Grid.SetRow(pathButtons, narrow ? 1 : 0);
                pathButtons.Width = narrow ? double.NaN : 118;
                foreach (var button in pathButtons.Children.OfType<Button>())
                {
                    button.Width = narrow ? double.NaN : 118;
                    button.Padding = new Thickness(narrow ? 8 : 12, 5);
                }
            };
            Grid.SetRow(pathEditorLayout, 1);
            content.Children.Add(pathEditorLayout);
            Grid.SetRow(pathEntry, 2);
            content.Children.Add(pathEntry);
        }
        else { Grid.SetRow(value, 1); content.Children.Add(value); }
        var tools = new WrapPanel { Children = { browse, locate } };
        Grid.SetRow(tools, 3);
        content.Children.Add(tools);
        var footer = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Margin = new Thickness(20, 0, 20, 12), Spacing = 8, Children = { cancel, save },
        };
        var nameHeader = new StackPanel
        {
            Margin = new Thickness(20, 20, 20, 12), Spacing = 10,
            Children =
            {
                new TextBlock { Text = labels("settings.environment.name") },
                name, hint,
            },
        };
        var editorLayout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        editorLayout.Children.Add(nameHeader);
        Grid.SetRow(content, 1);
        editorLayout.Children.Add(content);
        Grid.SetRow(footer, 2);
        editorLayout.Children.Add(footer);
        return editorLayout;
    }
}

/// <summary>Owns the PATH edit dialog's list and current item so both controls stay in sync.</summary>
internal sealed partial class EnvironmentPathEditor : ObservableObject
{
    public ObservableCollection<EnvironmentPathEntry> Entries { get; }

    [ObservableProperty] private EnvironmentPathEntry? _selectedEntry;

    public bool HasSelection => SelectedEntry is not null;
    public string JoinedValue => string.Join(_separator, Entries.Select(entry => entry.Value));
    private readonly string _separator;
    public event Action? Changed;
    public EnvironmentPathEntry? InvalidEntry => Entries.FirstOrDefault(entry => entry.Value.Contains(_separator, StringComparison.Ordinal));
    public string? ErrorKey => InvalidEntry != null
        ? "settings.environment.path_separator"
        : Entries.Sum(entry => (long)entry.Value.Length) + Entries.Count - 1 > EnvironmentValidation.MaximumValueLength
            ? "settings.environment.path_length" : null;

    private void EntryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => Changed?.Invoke();

    public EnvironmentPathEditor(string value, bool isPath, string separator)
    {
        _separator = separator;
        Entries = new ObservableCollection<EnvironmentPathEntry>(isPath
            ? value.Split(separator, StringSplitOptions.None).Select(entry => new EnvironmentPathEntry(entry))
            : Array.Empty<EnvironmentPathEntry>());
        foreach (var entry in Entries) entry.PropertyChanged += EntryChanged;
        Entries.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null)
                foreach (EnvironmentPathEntry entry in e.OldItems) entry.PropertyChanged -= EntryChanged;
            if (e.NewItems != null)
                foreach (EnvironmentPathEntry entry in e.NewItems) entry.PropertyChanged += EntryChanged;
            Changed?.Invoke();
        };
    }

    partial void OnSelectedEntryChanged(EnvironmentPathEntry? value) => OnPropertyChanged(nameof(HasSelection));

    public void Add()
    {
        var entry = new EnvironmentPathEntry("");
        Entries.Add(entry);
        SelectedEntry = entry;
    }

    public void RemoveSelected()
    {
        if (SelectedEntry is not { } entry) return;
        var index = Entries.IndexOf(entry);
        if (index < 0) return;
        Entries.RemoveAt(index);
        SelectedEntry = Entries.Count == 0 ? null : Entries[Math.Min(index, Entries.Count - 1)];
    }

    public void MoveSelected(int offset)
    {
        if (SelectedEntry is not { } entry) return;
        var index = Entries.IndexOf(entry);
        var destination = index + offset;
        if (index < 0 || destination < 0 || destination >= Entries.Count) return;
        Entries.Move(index, destination);
        // ListBox may clear selection while processing the collection move.
        SelectedEntry = entry;
    }
}

internal sealed partial class EnvironmentPathEntry(string value) : ObservableObject
{
    [ObservableProperty] private string _value = value;
}
