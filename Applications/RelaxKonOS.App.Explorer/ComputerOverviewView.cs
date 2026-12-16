using RelaxKonOS.UI.Imaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.UI.Themes;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.App.Explorer;

/// <summary>Responsive This PC overview. Capacity is never inferred from file listings.</summary>
public sealed class ComputerOverviewView : ScrollViewer
{
    private readonly List<Button> _cards = [];
    internal IReadOnlyList<Button> Cards => _cards;
    internal event Action<ComputerDriveCard>? OpenRequested;
    internal event EventHandler<Avalonia.Interactivity.RoutedEventArgs>? ClearRequested;
    public ComputerOverviewView()
    {
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        ThemeResources.Bind(this, BackgroundProperty, "SurfaceBrush");
    }

    public void Update(IEnumerable<FileSystemEntryDto> drives, IEnumerable<CloudConnectionDto> accounts,
        Func<string, string> localize, Func<FileSystemEntryDto, string> formatCapacity, bool filtered, bool busy)
    {
        _cards.Clear();
        var sections = new StackPanel { Margin = new Thickness(20), Spacing = 18 };
        AddSection(sections, "explorer.devices_drives", drives.Where(d => d.Type == FileSystemEntryType.Drive).Select(drive => ComputerDriveCard.Local(drive, localize, formatCapacity)).ToArray(), localize);
        AddSection(sections, "explorer.cloud.title", accounts.Select(account => ComputerDriveCard.Cloud(account, localize)).ToArray(), localize);
        if (sections.Children.Count == 0 && !busy)
        {
            var message = new TextBlock
            {
                Name = "ComputerEmpty", Text = localize(filtered ? "explorer.no_matches" : "explorer.empty_view"),
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center
            };
            Avalonia.Automation.AutomationProperties.SetLiveSetting(message, Avalonia.Automation.AutomationLiveSetting.Polite);
            sections.Children.Add(message);
            if (filtered)
            {
                var clear = new Button { Name = "ClearComputerFilter", Content = localize("explorer.clear_filter"),
                    HorizontalAlignment = HorizontalAlignment.Center, Classes = { "primary" } };
                clear.Click += (_, e) => ClearRequested?.Invoke(clear, e);
                sections.Children.Add(clear);
            }
        }
        Content = sections;
    }

    private void AddSection(StackPanel parent, string title, IReadOnlyList<ComputerDriveCard> cards, Func<string, string> localize)
    {
        if (cards.Count == 0) return;
        parent.Children.Add(new TextBlock { Text = localize(title), FontSize = 17, FontWeight = FontWeight.SemiBold });
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemWidth = 302 };
        wrap.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 0) wrap.ItemWidth = Math.Min(302, e.NewSize.Width);
        };
        foreach (var card in cards)
        {
            var text = new StackPanel { Spacing = 5 };
            text.Children.Add(new TextBlock { Text = card.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = card.Detail, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            if (card.UsedPercent is { } used)
                text.Children.Add(new ProgressBar { Value = used, Minimum = 0, Maximum = 100, Height = 5 });
            text.Children.Add(new TextBlock { Text = card.Capacity, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
            layout.Children.Add(new ExplorerIcon { TreeIconKind = TreeNodeIconKind.Drive, Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(text, 1);
            layout.Children.Add(text);
            var button = new Button { Tag = card, Content = layout, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 112, Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(8), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.SizeChanged += (_, e) =>
            {
                var compact = e.NewSize.Width < 236;
                layout.Children[0].IsVisible = !compact;
                layout.ColumnSpacing = compact ? 0 : 12;
            };
            Avalonia.Automation.AutomationProperties.SetName(button, card.Name);
            Avalonia.Automation.AutomationProperties.SetHelpText(button, card.Detail);
            ToolTip.SetTip(button, card.ConnectionId is { } id ? $"{card.Name}\n{card.Detail}\n{id}" : card.Path);
            button.Click += (_, _) => OpenRequested?.Invoke(card);
            _cards.Add(button);
            wrap.Children.Add(button);
        }
        parent.Children.Add(wrap);
    }
}
