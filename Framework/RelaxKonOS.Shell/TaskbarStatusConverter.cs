using System.Globalization;
using Avalonia.Data.Converters;

namespace RelaxKonOS.Shell;

/// <summary>Text equivalent of the taskbar indicators, using the owning shell's live labels.</summary>
public sealed class TaskbarStatusConverter : IMultiValueConverter
{
    public static TaskbarStatusConverter Instance { get; } = new();

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is not [int count, bool active, bool attention, bool pinned,
                string windows, string activeLabel, string attentionLabel, string pinnedLabel])
            return string.Empty;

        var parts = new List<string>(3);
        if (attention) parts.Add(attentionLabel);
        else if (active) parts.Add(activeLabel);
        if (count > 0) parts.Add(string.Format(culture, windows, count));
        if (pinned) parts.Add(pinnedLabel);
        return string.Join(" · ", parts);
    }
}
