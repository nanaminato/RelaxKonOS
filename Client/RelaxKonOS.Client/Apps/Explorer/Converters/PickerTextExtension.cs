using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.Converters;

public enum PickerTextKind { Filter, Type, Size }

/// <summary>Reformat existing picker entries on language changes without replacing the selection.</summary>
public sealed class PickerTextExtension(PickerTextKind kind) : MarkupExtension, IMultiValueConverter
{
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var root = ((IRootObjectProvider)serviceProvider.GetService(typeof(IRootObjectProvider))!).RootObject;
        return new MultiBinding
        {
            Bindings =
            {
                new Binding("."),
                new Binding("DataContext") { Source = root },
                new Binding("DataContext.Language.CurrentLanguage") { Source = root },
            },
            Converter = this,
        };
    }

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (kind == PickerTextKind.Filter) return values[0] is ExplorerFileFilter filter ? filter.Label.Resolve() : string.Empty;
        if (values[0] is not FileSystemEntryDto entry || values[1] is not IExplorerBrowserModel model)
            return string.Empty;
        return kind == PickerTextKind.Size ? model.FormatEntrySize(entry) : model.DescribeEntry(entry);
    }
}
