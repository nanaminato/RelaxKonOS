using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.UI.Themes;
using RelaxKonOS.Examples.HelpCenter.Controls;
using RelaxKonOS.Examples.HelpCenter.Services;

namespace RelaxKonOS.Examples.HelpCenter.Views;

/// <summary>Two-pane help UI: language-aware tree on the left and a read-only Markdown renderer on the right.</summary>
public sealed class HelpCenterView : UserControl
{
    private readonly HelpCenterViewModel _viewModel;
    private readonly TreeView _tree;
    private readonly MarkdownDocumentView _document;
    private readonly TextBlock _status;

    public HelpCenterView(HelpCenterViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        var languagePicker = new ComboBox
        {
            ItemsSource = viewModel.Languages,
            SelectedItem = viewModel.SelectedLanguage,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<HelpLanguage>((language, _) => new TextBlock { Text = language.DisplayName }),
        };
        languagePicker.SelectionChanged += (_, _) =>
        {
            if (languagePicker.SelectedItem is HelpLanguage language)
                _viewModel.SelectLanguage(language.Code);
        };

        _tree = new TreeView
        {
            ItemsSource = viewModel.Tree,
            Margin = new Thickness(0, 14, 0, 0),
            ItemTemplate = new FuncTreeDataTemplate<HelpTreeNode>((node, _) => new TextBlock
            {
                Text = node.Title,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 4),
            }, node => node.Children),
        };
        _tree.SelectionChanged += (_, _) =>
        {
            if (_tree.SelectedItem is HelpTreeNode { Document: { } document })
                _viewModel.Open(document);
        };

        var left = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(languagePicker, Dock.Top);
        left.Children.Add(languagePicker);
        left.Children.Add(_tree);

        _document = new MarkdownDocumentView { Margin = new Thickness(30, 24) };
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 0, 24, 16) };
        ThemeResources.Bind(_status, TextBlock.ForegroundProperty, "DangerBrush");
        void UpdateStatus()
        {
            _status.Text = viewModel.Status;
            _status.IsVisible = !string.IsNullOrWhiteSpace(viewModel.Status);
        }
        UpdateStatus();
        var right = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_status, Dock.Bottom);
        right.Children.Add(_status);
        var reader = new ScrollViewer { Content = _document, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        right.Children.Add(reader);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*"), RowDefinitions = new RowDefinitions("*") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        Content = grid;
        SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 640;
            if (narrow == (grid.RowDefinitions.Count == 2)) return;
            grid.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "280,*");
            grid.RowDefinitions = new RowDefinitions(narrow ? "2*,3*" : "*");
            Grid.SetColumn(right, narrow ? 0 : 1);
            Grid.SetRow(right, narrow ? 1 : 0);
        };

        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(HelpCenterViewModel.Tree) or nameof(HelpCenterViewModel.SelectedLanguage))
            {
                _tree.ItemsSource = viewModel.Tree;
                languagePicker.SelectedItem = viewModel.SelectedLanguage;
            }
            if (change.PropertyName == nameof(HelpCenterViewModel.CurrentDocument))
            {
                _document.SetDocument(viewModel.CurrentDocument);
                reader.ScrollToHome();
            }
            if (change.PropertyName == nameof(HelpCenterViewModel.Status))
                UpdateStatus();
        };
        _document.SetDocument(viewModel.CurrentDocument);
    }
}
