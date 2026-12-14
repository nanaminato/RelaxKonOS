using System.Text.RegularExpressions;
using Avalonia.Controls;

namespace RelaxKonOS.App.Settings.Views;

public partial class TimeLanguagePageView : UserControl
{
    private static readonly Regex WordBreak = new(@"[\s_]+");

    private static readonly Regex Offset = new(@"^(?:UTC)?([+-])([0-9]{1,2})(:[0-9]{0,2})?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private string? _lastQuery;
    private string _text = "";
    private (string Value, bool IsOffset)[] _terms = [];

    public TimeLanguagePageView()
    {
        InitializeComponent();
        ZonePicker.TextFilter = MatchesZone;
    }

    private bool MatchesZone(string? query, string? label)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (string.IsNullOrEmpty(label)) return false;
        // AutoCompleteBox calls the filter once per label in the remote catalog.
        if (query != _lastQuery)
        {
            _lastQuery = query;
            _text = string.Create(query.Length, query, (span, source) =>
            {
                for (var i = 0; i < source.Length; i++)
                    span[i] = source[i] is >= '！' and <= '～' ? (char)(source[i] - 0xFEE0) : source[i];
            }).Trim();
            _terms = WordBreak.Split(_text).Where(word => word.Length > 0).Select(ParseTerm).ToArray();
        }
        if (label.Equals(_text, StringComparison.OrdinalIgnoreCase)) return true;
        if (_terms.Length == 0) return label.Contains(_text, StringComparison.OrdinalIgnoreCase);
        foreach (var term in _terms)
        {
            if (term.IsOffset
                ? !label.StartsWith(term.Value, StringComparison.OrdinalIgnoreCase)
                : !label.Contains(term.Value, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static (string Value, bool IsOffset) ParseTerm(string word)
    {
        var match = Offset.Match(word);
        if (!match.Success) return (word, false);
        return ($"UTC{match.Groups[1].Value}{match.Groups[2].Value.PadLeft(2, '0')}{match.Groups[3].Value}", true);
    }
}
