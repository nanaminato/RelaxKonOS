using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace RelaxKonOS.App.WebServers;

public sealed class LocExtension(string key) : MarkupExtension
{
    public bool InSiteRow { get; set; }
    public static IValueConverter Converter { get; } = new LabelConverter();

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(InSiteRow ? "DataContext.CurrentLanguage" : nameof(WebServerManagerViewModel.CurrentLanguage))
        {
            RelativeSource = InSiteRow ? new RelativeSource(RelativeSourceMode.FindAncestor)
                { AncestorType = typeof(Views.WebServerSiteDialogView) } : null,
            Converter = Converter,
            ConverterParameter = key,
        };

    private sealed class LabelConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is string language && parameter is string resource
                ? WebServerLocalization.Resolve(language, resource)
                : null;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            BindingOperations.DoNothing;
    }
}
