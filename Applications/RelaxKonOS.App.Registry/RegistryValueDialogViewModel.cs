using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Registry;

namespace RelaxKonOS.App.Registry;

/// <summary>Schema-driven value editor. The target address is fixed at construction and never follows a background selection.</summary>
public sealed partial class RegistryValueDialogViewModel : RegistryDialogModel
{
    private readonly IServerRegistry _client;
    private readonly Action<bool> _close;
    private readonly Action<RegistryEntryDto> _saved;
    private readonly RegistryEntryRow? _row;

    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private string? _error;
    public RegistryEntryDto? Entry { get; }
    [ObservableProperty] private string _name;
    [ObservableProperty] private RegistryValueType _valueType;
    public RegistryScope Scope { get; }
    public string Path { get; }
    public IReadOnlyList<RegistryValueType> ValueTypes { get; } = Enum.GetValues<RegistryValueType>();

    /// <summary>Logical editor the server declared. A new custom value has no schema, so it starts as plain text.</summary>
    public RegistryEditorKind Editor => Entry?.Schema.Editor ?? RegistryEditorKind.String;
    public bool IsBoolean => ValueType == RegistryValueType.Boolean;
    public bool IsSessionValidSetting => Entry is { Scope: RegistryScope.Server, Path: "Server\\Runtime", Name: "sessionValid" };
    public bool IsServerRuntimeSetting => Entry is { Scope: RegistryScope.Server, Path: "Server\\Runtime" };
    public string DisplayName => _row?.Labels.Name ?? Name;
    public string ValueTypeText => Text.Get("registry.type." + ValueType, ValueType.ToString());
    public bool IsEnum => Editor == RegistryEditorKind.Enum;
    public bool IsStringList => Editor == RegistryEditorKind.StringList;
    public bool IsInteger => !IsEnum && Editor == RegistryEditorKind.Integer;
    public bool IsNumber => ValueType == RegistryValueType.Number && !IsEnum && !IsInteger;
    public bool IsColor => Editor == RegistryEditorKind.Color;
    public bool IsJson => !IsStringList && ValueType == RegistryValueType.Json;
    public bool IsText => IsJson ? IsRawJson : !IsBoolean && !IsEnum && !IsNumber && !IsInteger && !IsStringList && !IsColor;
    public bool IsStructuredJson => IsJson && !IsRawJson;
    [ObservableProperty] private bool _isRawJson;

    public ObservableCollection<RegistryJsonNode> JsonRoots { get; } = [];
    [ObservableProperty] private RegistryJsonNode? _selectedJsonNode;

    partial void OnIsRawJsonChanged(bool value)
    {
        try
        {
            switch (value)
            {
                case true when JsonRoots.Count > 0:
                    ValueText = JsonSerializer.Serialize(JsonRoots[0].BuildValue(), new JsonSerializerOptions { WriteIndented = true });
                    break;
                case false when IsJson:
                {
                    var root = new RegistryJsonNode(Name, System.Text.Json.Nodes.JsonNode.Parse(ValueText)) { IsExpanded = true };
                    JsonRoots.Clear();
                    JsonRoots.Add(root);
                    SelectedJsonNode = root;
                    break;
                }
            }

            Error = null;
        }
        catch (Exception ex)
        {
            _isRawJson = !value;
            OnPropertyChanged(nameof(IsRawJson));
            Error = string.Format(Text.Get("registry.error.invalid_value", "Invalid registry value: {0}"), ex.Message);
        }
        OnPropertyChanged(nameof(IsText));
        OnPropertyChanged(nameof(IsStructuredJson));
    }

    public IReadOnlyList<RegistryValueChoiceDto> Choices => Entry is { Path: ClientPresentationPaths.Synchronization, Name: "mode" }
        ? Entry.Schema.Choices.Select(choice => new RegistryValueChoiceDto(Text.Get("registry.sync.mode." + choice.Value.GetString(), choice.Label), choice.Value)).ToArray()
        : Entry?.Schema.Choices ?? [];
    [ObservableProperty] private RegistryValueChoiceDto? _selectedChoice;
    [ObservableProperty] private decimal? _numberValue;
    public decimal Minimum => (decimal)(Entry?.Schema.Minimum ?? -1e12);
    public decimal Maximum => (decimal)(Entry?.Schema.Maximum ?? 1e12);

    /// <summary>Integer values can be inspected in hexadecimal without ever sending a non-numeric payload.</summary>
    [ObservableProperty] private bool _isHex;
    [ObservableProperty] private string _hexText = "";
    partial void OnIsHexChanged(bool value)
    {
        if (value) HexText = NumberValue is { } number ? FormatHex((long)number) : "";
        else if (TryParseHex(HexText, out var parsed)) NumberValue = parsed;
    }
    partial void OnHexTextChanged(string value)
    {
        if (IsHex && TryParseHex(value, out var parsed)) NumberValue = parsed;
    }

    /// <summary>Structured string list: add or remove rows instead of hand-writing JSON.</summary>
    public ObservableCollection<RegistryListItem> ListItems { get; } = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddListItemCommand))] private string _newListItem = "";
    public bool HasListItems => ListItems.Count > 0;

    /// <summary>A small, valid swatch set so a colour never needs to be typed or guessed.</summary>
    public IReadOnlyList<RegistryColorSwatch> Palette { get; } =
    [
        new("#000000"), new("#FFFFFF"), new("#808080"), new("#CCCCCC"), new("#E74856"),
        new("#16C60C"), new("#3B78FF"), new("#F9F1A5"), new("#00B7C3"), new("#B4009E"),
    ];

    public string ApplyText => Text.Get(Entry?.ApplyMode == RegistryApplyMode.Immediate ? "registry.apply.immediate" : "registry.apply.reopen");
    public Avalonia.Media.IBrush ColorPreview => Avalonia.Media.Color.TryParse(ValueText, out var color)
        ? new Avalonia.Media.SolidColorBrush(color) : Avalonia.Media.Brushes.Transparent;
    partial void OnValueTextChanged(string value) => OnPropertyChanged(nameof(ColorPreview));
    public bool CanChangeIdentity => Entry is null;
    public bool CanReset => Entry?.Schema.DefaultValue is not null;
    public string TargetLabel => Entry is { } entry
        ? entry.Scope == RegistryScope.Server ? $"{entry.Address.ServerId} → {Text.Get("registry.scope.server", "Server instance")} ({entry.Address.ScopeId:D}) → {Path}"
        : $"{entry.Address.ServerId} → {entry.OwnerUsername} ({entry.Address.OwnerUserId:D}) → {entry.Address.Scope} → {Path}"
        : Path;
    public string JsonTargetLabel => _row?.Document is { } document ? TargetLabel + " → " + document.Name + " → " + string.Join(" → ", _row.JsonPath) : TargetLabel;
    [ObservableProperty] private bool _booleanValue;

    private string _stringDraft = "";
    private bool _hasJsonDraft;
    private string _jsonDraft = "{}";

    partial void OnValueTypeChanging(RegistryValueType oldValue, RegistryValueType newValue)
    {
        if (Entry is not null) return;
        if (oldValue == RegistryValueType.String) _stringDraft = ValueText;
        if (oldValue == RegistryValueType.Json) _jsonDraft = ValueText;
    }

    partial void OnValueTypeChanged(RegistryValueType value)
    {
        if (Entry is null)
        {
            Error = null;
            if (value == RegistryValueType.String) ValueText = _stringDraft;
            if (IsJson) ValueText = _jsonDraft;
            if (IsJson && !_hasJsonDraft)
            {
                // A new document has no leaves to edit yet. Start in the text editor.
                _hasJsonDraft = true;
                IsRawJson = true;
            }
        }
        OnPropertyChanged(nameof(IsStructuredJson));
        OnPropertyChanged(nameof(IsJson)); OnPropertyChanged(nameof(IsBoolean)); OnPropertyChanged(nameof(IsText));
        OnPropertyChanged(nameof(IsNumber)); OnPropertyChanged(nameof(IsInteger));
    }

    public RegistryValueDialogViewModel(RegistryEntryRow row, IServerRegistry client, Action<bool> close, Action<RegistryEntryDto> saved) : base(row.Language, close)
    {
        _row = row;
        Entry = row.Source; _client = client; _close = close; _saved = saved; Scope = Entry.Scope; Path = Entry.Path; Name = Entry.Name; ValueType = Entry.ValueType;
        SetValue(Entry.DesiredValue);
    }
    public RegistryValueDialogViewModel(RegistryScope scope, string path, IServerRegistry client, Action<bool> close, Action<RegistryEntryDto> saved, ISystemLanguage? language = null) : base(language, close)
    { Scope = scope; Path = path; _client = client; _close = close; _saved = saved; Name = ""; ValueType = RegistryValueType.String; ValueText = ""; }

    public override bool HasChanges
    {
        get
        {
            if (Entry is null)
                return !string.IsNullOrWhiteSpace(Name) || ValueType != RegistryValueType.String || ValueText.Length != 0
                    || _jsonDraft != "{}" || BooleanValue || NumberValue is not null;
            if (IsStringList && !string.IsNullOrWhiteSpace(NewListItem)) return true;
            try { return !JsonElement.DeepEquals(Entry.DesiredValue, ReadDraft()); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or OverflowException or FormatException)
            {
                // Invalid input is still a draft, including malformed raw JSON and incomplete numbers.
                return true;
            }
        }
    }

    private JsonElement ReadDraft()
    {
        if (Entry is { } baseline && (Name != baseline.Name || ValueType != baseline.ValueType))
            throw new InvalidOperationException(Text.Get("registry.error.fixed_identity", "The field name and type are fixed."));
        if (IsColor && !Avalonia.Media.Color.TryParse(ValueText, out _))
            throw new InvalidOperationException(Text.Get("registry.error.invalid_color", "Enter a valid colour value."));
        if (IsHex && !TryParseHex(HexText, out _))
            throw new InvalidOperationException(Text.Get("registry.error.invalid_number", "Enter a valid number."));
        return IsEnum ? SelectedChoice?.Value ?? throw new InvalidOperationException(Text.Get("registry.error.choose_value", "Choose a value."))
            : IsStringList ? JsonSerializer.SerializeToElement(ListItems.Select(item => item.Value).ToArray())
            : IsInteger ? JsonSerializer.SerializeToElement(ParseInteger())
            : ValueType switch
            {
                RegistryValueType.String => JsonSerializer.SerializeToElement(ValueText),
                RegistryValueType.Boolean => JsonSerializer.SerializeToElement(BooleanValue),
                RegistryValueType.Number => JsonSerializer.SerializeToElement(NumberValue ?? throw new InvalidOperationException(Text.Get("registry.error.invalid_number", "Enter a valid number."))),
                _ => !IsRawJson && JsonRoots.Count > 0 ? JsonSerializer.SerializeToElement(JsonRoots[0].BuildValue()) : JsonSerializer.Deserialize<JsonElement>(ValueText),
            };
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task SaveAsync()
    {
        if (IsSaving) return;
        Error = null;
        try
        {
            if (Entry is null)
            {
                Name = Name.Trim();
                if (Name.Length == 0 || Name.IndexOfAny(['\\', '/', ':']) >= 0 || Name.Any(char.IsControl))
                {
                    Error = Text.Get("registry.value.invalid_name", "Enter a valid value name.");
                    return;
                }
            }
            if (IsStringList && !string.IsNullOrWhiteSpace(NewListItem)) AddListItem();
            var value = ReadDraft();
            if (Entry is not null && JsonElement.DeepEquals(Entry.DesiredValue, value))
            {
                _close(true);
                return;
            }
            var request = _row is { Document: not null } projected ? RegistryJsonProjection.Write(projected.Document!, projected.JsonPath, value)
                : new PutRegistryEntryRequest(Scope, Path, Name, ValueType, value, Entry is { } entry && entry.Name == Name ? entry.Revision : 0);
            IsSaving = true;
            var result = await _client.SaveAsync(request);
            if (Entry is { } expected && result.Address != expected.Address) throw new InvalidOperationException("Registry response target mismatch.");
            _saved(result);
            _close(true);
        }
        catch (RegistryRequestException ex) when (ex.Status == 409)
        {
            try
            {
                var latest = (await _client.ListValuesAsync(Scope, Path)).SingleOrDefault(value => value.Name == (_row?.Document?.Name ?? Name));
                var current = latest is not null && _row?.Document is not null
                    ? RegistryJsonProjection.Resolve(latest.DesiredValue, _row.JsonPath).ToString() : latest?.DesiredValue.ToString() ?? "";
                Error = string.Format(Text.Get("registry.error.conflict"), current);
            }
            catch { Error = Text.Get("registry.error.conflict_unknown"); }
        }
        catch (Exception ex)
        {
            Error = IsSaving ? ex.Message : string.Format(Text.Get("registry.error.invalid_value", "Invalid registry value: {0}"), ex.Message);
        }
        finally { IsSaving = false; }
    }

    private bool CanAddListItem => !string.IsNullOrWhiteSpace(NewListItem);

    [RelayCommand(CanExecute = nameof(CanAddListItem))]
    private void AddListItem()
    {
        var item = NewListItem?.Trim() ?? "";
        if (item.Length == 0) return;
        ListItems.Add(new RegistryListItem(item));
        NewListItem = "";
        OnPropertyChanged(nameof(HasListItems));
    }

    [RelayCommand]
    private void RemoveListItem(RegistryListItem? item)
    {
        if (item is null || !ListItems.Remove(item)) return;
        OnPropertyChanged(nameof(HasListItems));
    }

    [RelayCommand]
    private void PickColor(string? color)
    {
        if (!string.IsNullOrWhiteSpace(color)) ValueText = color;
    }

    private long ParseInteger() => NumberValue is { } number && decimal.Truncate(number) == number
        ? (long)number : throw new InvalidOperationException(Text.Get("registry.error.invalid_number", "Enter a valid number."));

    private static string FormatHex(long value) => "0x" + value.ToString("X", CultureInfo.InvariantCulture);

    private static bool TryParseHex(string? text, out long value)
    {
        value = 0;
        var trimmed = text?.Trim() ?? "";
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[2..];
        return trimmed.Length > 0 && long.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private void SetValue(JsonElement value)
    {
        JsonRoots.Clear();
        SelectedJsonNode = null;
        if (IsJson)
        {
            var root = new RegistryJsonNode(Name, System.Text.Json.Nodes.JsonNode.Parse(value.GetRawText())) { IsExpanded = true };
            JsonRoots.Add(root);
            SelectedJsonNode = root;
        }
        if (IsStringList)
        {
            ListItems.Clear();
            if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String) ListItems.Add(new RegistryListItem(item.GetString() ?? ""));
            OnPropertyChanged(nameof(HasListItems));
        }
        ValueText = ValueType == RegistryValueType.String ? value.GetString() ?? "" : IsJson
            ? JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }) : value.GetRawText();
        if (IsBoolean) BooleanValue = value.GetBoolean();
        if (IsNumber || IsInteger) NumberValue = value.GetDecimal();
        if (IsEnum) SelectedChoice = Choices.FirstOrDefault(choice => choice.Value.GetRawText() == value.GetRawText());
    }
    [RelayCommand] private void Reset()
    {
        if (IsSaving || Entry?.Schema.DefaultValue is not { } value) return;
        Error = null;
        NewListItem = "";
        SetValue(value);
        if (IsHex && NumberValue is { } number) HexText = FormatHex((long)number);
    }
}

/// <summary>One editable row of a structured string list.</summary>
public sealed partial class RegistryListItem : ObservableObject
{
    [ObservableProperty] private string _value;
    public RegistryListItem(string value) => _value = value;
}

/// <summary>One palette entry: the canonical colour text plus the brush rendered for it.</summary>
public sealed class RegistryColorSwatch(string value)
{
    public string Value { get; } = value;
    public Avalonia.Media.IBrush Brush { get; } = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(value));
}
