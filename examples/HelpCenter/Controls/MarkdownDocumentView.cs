using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using RelaxKonOS.Examples.HelpCenter.Services;
using RelaxKonOS.UI.Themes;

namespace RelaxKonOS.Examples.HelpCenter.Controls;

/// <summary>
/// Small, safe, read-only Markdown presenter for offline package documentation. It deliberately
/// supports the guide subset (headings, paragraphs, lists, code fences, and rules) and never
/// interprets HTML or executes external content.
/// </summary>
public sealed class MarkdownDocumentView : UserControl
{
    private readonly StackPanel _content = new() { Spacing = 10 };

    private readonly List<(Control Block, TextBlock Text)> _matches = [];
    private int _current = -1;
    internal int MatchCount => _matches.Count;
    internal int MatchNumber => _current + 1;

    public MarkdownDocumentView()
    {
        Content = _content;
        Styles.Add(new Style(x => x.OfType<TextBlock>().Class("searchMatch"))
        {
            Setters = { new Setter(TextBlock.BackgroundProperty, new DynamicResourceExtension("TextSelectionBrush")) }
        });
    }

    internal void ClearMatch()
    {
        if (_current >= 0) _matches[_current].Text.Classes.Remove("searchMatch");
        _matches.Clear();
        _current = -1;
    }

    internal void RevealMatch(ScrollViewer reader, string[] terms)
    {
        ClearMatch();
        var first = -1;
        var best = 0;
        foreach (var block in _content.Children)
        {
            var text = block switch
            {
                Grid row => row.Children.LastOrDefault() as TextBlock,
                Border border => border.Child as TextBlock,
                _ => block as TextBlock
            };
            if (text?.Text is not { } value) continue;
            var count = terms.Count(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));
            if (count == 0) continue;
            _matches.Add((block, text));
            if (count <= best) continue;
            best = count;
            first = _matches.Count - 1;
        }
        if (first >= 0) ShowMatch(reader, first);
    }

    internal bool MoveMatch(ScrollViewer reader, bool previous)
    {
        if (_current < 0) return false;
        ShowMatch(reader, (_current + (previous ? -1 : 1) + _matches.Count) % _matches.Count);
        return true;
    }

    private void ShowMatch(ScrollViewer reader, int index)
    {
        if (_current >= 0) _matches[_current].Text.Classes.Remove("searchMatch");
        _current = index;
        var (block, text) = _matches[index];
        text.Classes.Add("searchMatch");
        reader.Offset = new Vector(0, block.Bounds.Y);
    }

    internal readonly record struct ReadingPosition(int Block, double Fraction, double Offset, double Width, bool AtEnd);

    internal ReadingPosition Capture(ScrollViewer reader)
    {
        var offset = reader.Offset.Y;
        var end = offset > 0 && offset >= reader.Extent.Height - reader.Viewport.Height - 1;
        var y = offset - Margin.Top;
        for (var i = 0; i < _content.Children.Count; i++)
        {
            var bounds = _content.Children[i].Bounds;
            if (bounds.Bottom <= y) continue;
            return new(i, Math.Max(0, y - bounds.Y) / Math.Max(1, bounds.Height), offset, Bounds.Width, end);
        }
        return new(-1, 0, offset, Bounds.Width, end);
    }

    internal void Restore(ScrollViewer reader, ReadingPosition position)
    {
        var bottom = Math.Max(0, reader.Extent.Height - reader.Viewport.Height);
        var y = position.Offset;
        if (position.AtEnd) y = bottom;
        else if (y > 0 && position.Width != Bounds.Width && position.Block >= 0 && position.Block < _content.Children.Count)
        {
            var bounds = _content.Children[position.Block].Bounds;
            y = Margin.Top + bounds.Y + bounds.Height * position.Fraction;
        }
        reader.Offset = new Vector(0, Math.Clamp(y, 0, bottom));
    }

    public void SetDocument(HelpDocument? document)
    {
        ClearMatch();
        _content.Children.Clear();
        if (document is null)
        {
            _content.Children.Add(new TextBlock { Text = "No guide is available.", FontSize = 18 });
            return;
        }

        var lines = document.Markdown.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        var codeLines = new List<string>();
        var inCode = false;

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            _content.Children.Add(CreateText(string.Join(" ", paragraph), 16));
            paragraph.Clear();
        }

        void AddListItem(string marker, string text)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(8, 0, 0, 0) };
            var prefix = CreateText(marker, 16);
            prefix.MinWidth = 24;
            var body = CreateText(text, 16);
            Grid.SetColumn(body, 1);
            row.Children.Add(prefix);
            row.Children.Add(body);
            _content.Children.Add(row);
        }

        void FlushCode()
        {
            if (codeLines.Count == 0) return;
            var text = new TextBlock
            {
                Text = string.Join(Environment.NewLine, codeLines),
                FontFamily = FontFamily.Default,
                TextWrapping = TextWrapping.Wrap,
            };
            ThemeResources.Bind(text, TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var block = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(14), Child = text };
            ThemeResources.Bind(block, Border.BackgroundProperty, "SurfaceSunkenBrush");
            _content.Children.Add(block);
            codeLines.Clear();
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                if (inCode) FlushCode();
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                codeLines.Add(rawLine);
                continue;
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                continue;
            }
            if (line is "---" or "***")
            {
                FlushParagraph();
                var rule = new Border { Height = 1, Margin = new Thickness(0, 8) };
                ThemeResources.Bind(rule, Border.BackgroundProperty, "BorderDefaultBrush");
                _content.Children.Add(rule);
                continue;
            }
            var heading = line.TakeWhile(character => character == '#').Count();
            if (heading > 0 && line.Length > heading && line[heading] == ' ')
            {
                FlushParagraph();
                _content.Children.Add(CreateText(line[(heading + 1)..], heading == 1 ? 28 : heading == 2 ? 22 : 18, FontWeight.SemiBold));
                continue;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                AddListItem("•", line[2..]);
                continue;
            }
            var number = line.IndexOf(". ", StringComparison.Ordinal);
            if (number > 0 && line[..number].All(char.IsDigit))
            {
                FlushParagraph();
                AddListItem(line[..(number + 1)], line[(number + 2)..]);
                continue;
            }
            paragraph.Add(line.Trim());
        }
        FlushParagraph();
        if (inCode) FlushCode();
    }

    private static TextBlock CreateText(string text, double fontSize, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = fontSize,
        FontWeight = weight ?? FontWeight.Normal,
        TextWrapping = TextWrapping.Wrap,
    };
}
