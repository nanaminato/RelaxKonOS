using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.App.Explorer;

public sealed class LocExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var root = ((IRootObjectProvider)serviceProvider.GetService(typeof(IRootObjectProvider))!).RootObject;
        return new MultiBinding
        {
            Bindings =
            {
                new Binding("DataContext") { Source = root },
                new Binding("DataContext.Language.CurrentLanguage") { Source = root },
            },
            Converter = new LabelConverter(key),
        };
    }

    private sealed class LabelConverter(string key) : IMultiValueConverter
    {
        public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            values[0] is IExplorerBrowserModel model ? model.Localize(key) : string.Empty;
    }
}

public sealed class EntryTextConverter : IValueConverter
{
    internal IExplorerBrowserModel? Model { get; set; }
    public bool ShowSize { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Model is { } model && value is FileSystemEntryDto entry
            ? ShowSize ? model.FormatEntrySize(entry) : model.DescribeEntry(entry)
            : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class EntryIsEditingConverter : IMultiValueConverter
{
    internal IExplorerBrowserModel? Model { get; set; }

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var matches = values.Count >= 2 && values[0] is FileSystemEntryDto entry
            && values[1] is FileSystemEntryDto editing && Model?.PathsEqual(entry.Path, editing.Path) == true;
        return parameter as string == "inverse" ? !matches : matches;
    }
}

public sealed class CutEntryOpacityConverter : IMultiValueConverter
{
    internal IExplorerBrowserModel? Model { get; set; }

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var normal = parameter as string == "secondary" ? 0.8 : 1;
        return values.Count >= 2 && values[0] is FileSystemEntryDto entry
            && values[1] is IReadOnlyList<string> paths && Model is { } model
            && paths.Any(path => model.PathsEqual(path, entry.Path)) ? normal * 0.5 : normal;
    }
}
