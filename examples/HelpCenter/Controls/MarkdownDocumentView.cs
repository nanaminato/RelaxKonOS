using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input.Platform;
using Avalonia.Layout;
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
    private readonly List<TextBlock> _headings = [];
    internal IReadOnlyList<TextBlock> Headings => _headings;
    private readonly StackPanel _content = new() { Spacing = 10 };

    private readonly List<(Control Block, TextBlock Text)> _matches = [];
    private int _current = -1;
    internal int MatchCount => _matches.Count;
    internal int MatchNumber => _current + 1;

    public MarkdownDocumentView()
    {
        Content = _content;
        Styles.Add(new Style(x => x.Is<TextBlock>().Class("searchMatch"))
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

    private int CollectMatches(string[] terms)
    {
        ClearMatch();
        var phrase = string.Join(' ', terms);
        var first = -1;
        var best = 0;
        foreach (var block in _content.Children)
        {
            var text = block switch
            {
                Grid row => row.Children.LastOrDefault() as TextBlock,
                Border { Child: Grid code } => code.Children.OfType<SelectableTextBlock>().SingleOrDefault(),
                _ => block as TextBlock
            };
            if (text?.Text is not { } value) continue;
            var searchable = HelpCenterViewModel.FoldWidth(value);
            var score = HelpCenterViewModel.PassageScore(searchable, terms, phrase);
            if (score == 0) continue;
            _matches.Add((block, text));
            if (score <= best) continue;
            best = score;
            first = _matches.Count - 1;
        }
        return first;
    }

    internal void RevealMatch(ScrollViewer reader, string[] terms)
    {
        var first = CollectMatches(terms);
        if (first >= 0) ShowMatch(reader, first);
    }

    internal bool ResumeMatch(ScrollViewer reader, string[] terms, bool previous)
    {
        if (CollectMatches(terms) < 0) return false;
        var top = reader.Offset.Y;
        var index = previous
            ? _matches.FindLastIndex(hit => hit.Block.Bounds.Y < top - 1)
            : _matches.FindIndex(hit => hit.Block.Bounds.Y > top + 1);
        if (index < 0) index = previous ? _matches.Count - 1 : 0;
        ShowMatch(reader, index);
        return true;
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

    public void SetDocument(HelpDocument? document, HelpLabels labels)
    {
        ClearMatch();
        _headings.Clear();
        _content.Children.Clear();
        if (document is null)
        {
            _content.Children.Add(new TextBlock { Text = labels.Unavailable, FontSize = 18 });
            return;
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

        void AddCode(string code)
        {
            var text = new SelectableTextBlock
            {
                Text = code,
                FontFamily = FontFamily.Default,
                TextWrapping = TextWrapping.Wrap,
            };
            ThemeResources.Bind(text, TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var copy = new Button
            {
                Name = "CopyGuideCode", Content = labels.CopyCode, MinHeight = 32,
                IsEnabled = !string.IsNullOrWhiteSpace(code), Padding = new Thickness(10, 4)
            };
            var status = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
                FontSize = 12, Margin = new Thickness(0, 0, 6, 0)
            };
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            ThemeResources.Bind(status, TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var writing = false;
            copy.Click += async (_, _) =>
            {
                if (writing) return;
                writing = true;
                status.Text = string.Empty;
                var copied = false;
                try
                {
                    if (TopLevel.GetTopLevel(copy)?.Clipboard is { } clipboard)
                    {
                        await clipboard.SetTextAsync(code);
                        copied = true;
                    }
                }
                catch (Exception)
                {
                    // Clipboard ownership can change during the write. Keep the code available to retry.
                }
                finally { writing = false; }
                status.Text = copied ? labels.Copied : labels.CopyFailed;
            };
            var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowSpacing = 8 };
            Grid.SetColumn(copy, 1);
            Grid.SetRow(text, 1);
            Grid.SetColumnSpan(text, 2);
            layout.Children.Add(status);
            layout.Children.Add(copy);
            layout.Children.Add(text);
            var block = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Child = layout };
            ThemeResources.Bind(block, Border.BackgroundProperty, "SurfaceSunkenBrush");
            _content.Children.Add(block);
        }

        foreach (var block in document.Blocks)
        {
            switch (block.Kind)
            {
                case GuideBlockKind.Code:
                    AddCode(block.Text);
                    break;
                case GuideBlockKind.ListItem:
                    AddListItem(block.Marker, block.Text);
                    break;
                case GuideBlockKind.Rule:
                    var rule = new Border { Height = 1, Margin = new Thickness(0, 8) };
                    ThemeResources.Bind(rule, Border.BackgroundProperty, "BorderDefaultBrush");
                    _content.Children.Add(rule);
                    break;
                case GuideBlockKind.Heading:
                    var size = block.Level switch { 1 => 28, 2 => 22, _ => 18 };
                    var heading = CreateText(block.Text, size, FontWeight.SemiBold);
                    _headings.Add(heading);
                    _content.Children.Add(heading);
                    break;
                case GuideBlockKind.Paragraph:
                    _content.Children.Add(CreateText(block.Text, 16));
                    break;
            }
        }
    }

    private static TextBlock CreateText(string text, double fontSize, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = fontSize,
        FontWeight = weight ?? FontWeight.Normal,
        TextWrapping = TextWrapping.Wrap,
    };
}
