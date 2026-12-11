using System.Globalization;
using Avalonia.Data.Converters;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.App.ComponentCenter;

public sealed class NginxManagementLabel : IMultiValueConverter
{
    public static NginxManagementLabel Instance { get; } = new();

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values[1] is not Func<string, string> label) return string.Empty;
        return label(values[0] switch
        {
            WebServerManagementMode.Managed => "webservers.enum.management.managed",
            WebServerManagementMode.Integrated => "webservers.enum.management.integrated",
            _ => "webservers.enum.unknown",
        });
    }
}
