using Avalonia;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Threading;
using AvaloniaEdit.Search;
using AvaloniaEdit.Editing;
using RelaxKonOS.WindowManager;
using AvaloniaEdit.Highlighting;
using Avalonia.Input;

namespace RelaxKonOS.App.CodeEditor;

public partial class CodeEditorView : UserControl
{
    private const double DefaultSidebarWidth = 250;
    private const double SidebarSplitterWidth = 6;

    private CodeEditorViewModel? _viewModel;
    private readonly SearchPanel _searchPanel;
    private double _sidebarWidth = DefaultSidebarWidth;
    private bool _projectLayout;
    private CodeEditorDocument? _displayedDocument;

    private ColumnDefinition SidebarColumn => EditorContentGrid.ColumnDefinitions[1];
    private ColumnDefinition SidebarSplitterColumn => EditorContentGrid.ColumnDefinitions[2];
    public Control ProjectToolContent => FolderPanel;

    public CodeEditorView()
    {
        InitializeComponent();
        _searchPanel = SearchPanel.Install(Editor);
        // Keep the interactive overlay above all text-area layers, including the caret.
        // Otherwise those layers can intercept clicks on the search and replace controls.
        _searchPanel.ZIndex = int.MaxValue;
        _searchPanel.TemplateApplied += (_, _) => ArrangeSearch();
        Editor.SizeChanged += (_, _) => ArrangeSearch();
        SizeChanged += (_, e) =>
        {
            HeaderMenu.IsVisible = e.NewSize.Width >= 600;
            CompactMenu.IsVisible = !HeaderMenu.IsVisible;
            DockPanel.SetDock(TextMetrics, HeaderMenu.IsVisible ? Dock.Right : Dock.Bottom);
            TextMetrics.Margin = HeaderMenu.IsVisible ? new Thickness(12, 0, 0, 0) : new Thickness(0, 4, 0, 0);
            SidebarColumn.MaxWidth = Math.Max(160, e.NewSize.Width - 320);
            if (!_projectLayout && _viewModel is not null)
                _viewModel.IsCompactLayout = e.NewSize.Width < 600;
        };
        DocumentTabs.SizeChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (DocumentTabs.SelectedItem is { } document) DocumentTabs.ScrollIntoView(document);
        }, DispatcherPriority.Loaded);
        DocumentTabs.SelectionChanged += (_, _) =>
        {
            if (DocumentTabs.SelectedItem is { } document) DocumentTabs.ScrollIntoView(document);
        };
        Editor.Document.TextChanged += OnEditorTextChanged;
        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_viewModel is not null) _viewModel.CaretPosition = $"{Editor.TextArea.Caret.Line}:{Editor.TextArea.Caret.Column}";
        };
        DataContextChanged += OnDataContextChanged;
    }

    public void AttachWindowHeader(ManagedWindow window)
    {
        foreach (var block in new Control[] { HeaderLeading, HeaderCenter, HeaderTrailing, HeaderTabs })
            block.DataContext = DataContext;
        HeaderHost.Children.Clear();
        window.View.HeaderLeading = HeaderLeading;
        window.View.HeaderCenter = HeaderCenter;
        window.View.HeaderTrailing = HeaderTrailing;
        window.View.HeaderTabs = HeaderTabs;
    }

    /// <summary>Reuse the editor/session without an application menu or nested activity bar.</summary>
    public void UseProjectLayout()
    {
        _projectLayout = true;
        HeaderHost.Children.Clear();
        HeaderHost.ColumnDefinitions = new ColumnDefinitions("*");
        HeaderHost.RowDefinitions = new RowDefinitions("Auto");
        Grid.SetRow(HeaderTabs, 0);
        Grid.SetColumn(HeaderTabs, 0);
        Grid.SetColumnSpan(HeaderTabs, 1);
        HeaderHost.Children.Add(HeaderTabs);
        ActivityBar.IsVisible = false;
        FolderActions.IsVisible = false;
        FolderToolbar.IsVisible = false;
        FolderSplitter.IsVisible = false;
        EditorStatusBar.IsVisible = false;
        EditorContentGrid.Children.Remove(FolderPanel);
        FolderPanel.DataContext = DataContext;
        FolderPanel.IsVisible = true;
        EditorContentGrid.ColumnDefinitions[0].Width = new GridLength(0);
        SidebarColumn.Width = new GridLength(0);
        SidebarSplitterColumn.Width = new GridLength(0);
    }

    private async void ProjectTree_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_projectLayout && _viewModel?.SelectedFolderNode is { IsDirectory: false, IsPlaceholder: false } node)
        {
            await _viewModel.OpenPathAsync(node.Path);
            e.Handled = true;
        }
    }

    private void FolderPanel_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _viewModel?.IsCompactFolderOpen != true) return;
        _viewModel.IsCompactFolderOpen = false;
        FolderToggle.Focus();
        e.Handled = true;
    }

    private async void ProjectTree_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel?.SelectedFolderNode is not { IsPlaceholder: false } node) return;
        switch (e.Key)
        {
            case Key.Enter when !node.IsDirectory:
                await _viewModel.OpenPathAsync(node.Path);
                e.Handled = true;
                break;
            case Key.F2 when !node.IsWorkspaceRoot:
                await _viewModel.PerformTreeActionAsync(node, EditorTreeAction.Rename);
                e.Handled = true;
                break;
            case Key.Delete when !node.IsWorkspaceRoot:
                await _viewModel.PerformTreeActionAsync(node, EditorTreeAction.Delete);
                e.Handled = true;
                break;
        }
    }

    private void ArrangeSearch()
    {
        var border = _searchPanel.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_Border");
        if (border?.Child is Grid fields)
        {
            border.Padding = new Thickness(4);
            border.Child = null;
            border.Child = new ScrollViewer
            {
                Content = fields,
                AllowAutoHide = false,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            };
        }
        if (border?.Child is ScrollViewer scroll)
            scroll.MaxHeight = Math.Max(36, Editor.Bounds.Height - 20);

        // AvaloniaEdit puts a fixed-width field and all its commands in one horizontal stack.
        // On first open the new scroll presenter has not attached its content yet.
        if (border?.Child is not ScrollViewer { Content: Grid content }) return;
        foreach (var field in content.GetVisualDescendants().OfType<TextBox>()
                     .Where(box => box.Name is "PART_searchTextBox" or "PART_replaceTextBox").ToArray())
        {
            if (field.GetVisualParent() is not StackPanel row) continue;
            var buttons = row.Children.OfType<Button>().ToArray();
            if (buttons.Length != 0)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                foreach (var button in buttons)
                {
                    row.Children.Remove(button);
                    actions.Children.Add(button);
                }
                row.Children.Add(actions);
            }
            // Leave room for the line-number gutter, expander, panel padding and vertical scrollbar.
            var compact = Editor.Bounds.Width < 520;
            row.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
            field.Width = compact ? Math.Clamp(Editor.Bounds.Width - 124, 144, 265) : 265;
        }
    }

    public void FocusFind() => OpenSearch(false);

    public void FocusReplace() => OpenSearch(true);

    private void OpenSearch(bool replace)
    {
        if (_viewModel?.IsTextDocument != true || (replace && _viewModel.IsReadOnly)) return;
        _viewModel.IsCompactFolderOpen = false;
        var selection = Editor.TextArea.Selection;
        // Switching modes inside the panel must not copy its own highlighted result.
        var fromDocument = Editor.TextArea.IsKeyboardFocusWithin && !_searchPanel.IsKeyboardFocusWithin;
        if ((_searchPanel.IsClosed || fromDocument) && !selection.IsEmpty && selection is not RectangleSelection
            && selection.StartPosition.Line == selection.EndPosition.Line)
        {
            var text = Editor.SelectedText;
            _searchPanel.SearchPattern = _searchPanel.UseRegex
                ? System.Text.RegularExpressions.Regex.Escape(text)
                : text;
        }
        _searchPanel.Open();
        _searchPanel.IsReplaceMode = replace;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_searchPanel.IsOpened) return;
            _searchPanel.UpdateLayout();
            ArrangeSearch();
            _searchPanel.Reactivate();
        }, DispatcherPriority.Loaded);
    }

    private void DocumentPicker_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        => DocumentPickerButton.Flyout?.Hide();

    public void CycleDocument(int direction)
    {
        if (_viewModel?.ActiveDocument is not { } active || _viewModel.OpenDocuments.Count == 0) return;
        var documents = _viewModel.OpenDocuments;
        _viewModel.ActiveDocument = documents[(documents.IndexOf(active) + direction + documents.Count) % documents.Count];
    }

    private void Find_Click(object? sender, RoutedEventArgs e) => FocusFind();
    private void Replace_Click(object? sender, RoutedEventArgs e) => FocusReplace();

    private void OnDataContextChanged(object? sender, EventArgs eventArgs)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = DataContext as CodeEditorViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            SyncTextDocument();
            Editor.IsReadOnly = _viewModel.IsReadOnly || !_viewModel.IsTextDocument;
            UpdateSyntaxHighlighting(_viewModel.CurrentPath);
            _viewModel.IsCompactLayout = !_projectLayout && Bounds.Width is > 0 and < 600;
            UpdateSidebarLayout(_viewModel);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        switch (eventArgs.PropertyName)
        {
            case nameof(CodeEditorViewModel.Text) or nameof(CodeEditorViewModel.ActiveDocument):
                SyncTextDocument();
                break;
            case nameof(CodeEditorViewModel.IsReadOnly) or nameof(CodeEditorViewModel.IsTextDocument) when _viewModel is not null:
            {
                Editor.IsReadOnly = _viewModel.IsReadOnly || !_viewModel.IsTextDocument;
                if (!_viewModel.IsTextDocument) _searchPanel.Close();
                else if (_viewModel.IsReadOnly) _searchPanel.IsReplaceMode = false;
                break;
            }
            case nameof(CodeEditorViewModel.CurrentPath):
                UpdateSyntaxHighlighting(_viewModel?.CurrentPath);
                break;
            case nameof(CodeEditorViewModel.ShowFolderPanel) when _viewModel is not null:
                UpdateSidebarLayout(_viewModel);
                break;
            case nameof(CodeEditorViewModel.IsCompactFolderOpen) when _viewModel?.IsCompactFolderOpen == true:
                Dispatcher.UIThread.Post(() =>
                {
                    if (_viewModel?.IsCompactFolderOpen != true) return;
                    if (_viewModel.WorkspaceRoots.Count == 0) AddFolderButton.Focus();
                    else ProjectTree.Focus();
                }, DispatcherPriority.Loaded);
                break;
        }
    }

    private void OnEditorTextChanged(object? sender, EventArgs eventArgs)
    {
        if (_viewModel is not null && _viewModel.Text != Editor.Text)
            _viewModel.Text = Editor.Text;
    }

    private void SyncTextDocument()
    {
        if (_viewModel is null) return;
        var document = _viewModel.ActiveDocument;
        var switched = !ReferenceEquals(_displayedDocument, document);
        if (switched)
        {
            if (_displayedDocument is { } previous)
            {
                previous.CaretOffset = Editor.CaretOffset;
                var selection = Editor.TextArea.Selection;
                previous.SavedSelection = selection.IsEmpty ? null :
                    (selection.StartPosition, selection.EndPosition, selection is RectangleSelection);
                previous.VerticalOffset = Editor.VerticalOffset;
                previous.HorizontalOffset = Editor.HorizontalOffset;
            }
            Editor.Document.TextChanged -= OnEditorTextChanged;
            Editor.Document = document is null ? new AvaloniaEdit.Document.TextDocument()
                : document.EditorBuffer ??= new AvaloniaEdit.Document.TextDocument(_viewModel.Text);
            _displayedDocument = document;
            Editor.Document.TextChanged += OnEditorTextChanged;
            Editor.CaretOffset = Math.Clamp(document?.CaretOffset ?? 0, 0, Editor.Document.TextLength);
            Editor.ScrollToVerticalOffset(document?.VerticalOffset ?? 0);
            Editor.ScrollToHorizontalOffset(document?.HorizontalOffset ?? 0);
        }
        if (Editor.Text == _viewModel.Text)
        {
            // Keep the anchor and the moving end distinct for backwards selections.
            if (switched && document?.SavedSelection is { } saved)
                Editor.TextArea.Selection = saved.Rectangular
                    ? new RectangleSelection(Editor.TextArea, saved.Start, saved.End)
                    : Selection.Create(Editor.TextArea, Editor.Document.GetOffset(saved.Start.Location),
                        Editor.Document.GetOffset(saved.End.Location));
        }
        else
        {
            var caret = Editor.CaretOffset;
            Editor.Document.TextChanged -= OnEditorTextChanged;
            Editor.TextArea.ClearSelection();
            Editor.Text = _viewModel.Text;
            Editor.Document.UndoStack.ClearAll();
            Editor.Document.TextChanged += OnEditorTextChanged;
            Editor.CaretOffset = Math.Min(caret, Editor.Document.TextLength);
        }
    }

    private void UpdateSyntaxHighlighting(string? path)
    {
        Editor.SyntaxHighlighting = string.IsNullOrWhiteSpace(path)
            ? null
            : HighlightingManager.Instance.GetDefinitionByExtension(Path.GetExtension(path));
    }

    /// <summary>Collapsing the sidebar releases its space while retaining the user's dragged width.</summary>
    private void UpdateSidebarLayout(CodeEditorViewModel model)
    {
        if (_projectLayout) return;
        Grid.SetColumnSpan(FolderPanel, model.IsCompactLayout ? 3 : 1);
        FolderSplitter.IsVisible = !model.IsCompactLayout && model.ShowFolderPanel;
        if (FolderSplitter.IsVisible)
        {
            SidebarColumn.Width = new GridLength(_sidebarWidth, GridUnitType.Pixel);
            SidebarSplitterColumn.Width = new GridLength(SidebarSplitterWidth, GridUnitType.Pixel);
            return;
        }

        if (SidebarColumn.Width.Value > 0)
            _sidebarWidth = SidebarColumn.Width.Value;

        SidebarColumn.Width = new GridLength(0, GridUnitType.Pixel);
        SidebarSplitterColumn.Width = new GridLength(0, GridUnitType.Pixel);
    }
}
