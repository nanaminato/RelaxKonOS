using System.Text.RegularExpressions;
using Avalonia.Controls;

namespace RelaxKonOS.App.Settings.Views;

public partial class TimeLanguagePageView : UserControl
{
    private static readonly Regex WordBreak = new(@"[\s_]+");

    public TimeLanguagePageView()
    {
        InitializeComponent();
        ZonePicker.TextFilter = MatchesZone;
    }

    private static bool MatchesZone(string? query, string? label)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (string.IsNullOrEmpty(label)) return false;
        var text = query.Trim();
        if (label.Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
        var words = WordBreak.Replace(text, " ");
        return words != " " && WordBreak.Replace(label, " ").Contains(words, StringComparison.OrdinalIgnoreCase);
    }
}
