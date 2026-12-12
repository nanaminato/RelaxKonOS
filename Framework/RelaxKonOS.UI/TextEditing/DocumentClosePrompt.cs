using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace RelaxKonOS.UI.TextEditing;

public enum DocumentCloseChoice { Cancel, Save, Discard }

public sealed class DocumentClosePrompt : UserControl
{
    public DocumentClosePrompt(string path, string saveLabel, string discardLabel, string cancelLabel,
        Action<DocumentCloseChoice> close)
    {
        Button Choice(string label, DocumentCloseChoice choice)
        {
            var button = new Button { Content = label, Margin = new Thickness(4) };
            button.Click += (_, _) => close(choice);
            return button;
        }

        var save = Choice(saveLabel, DocumentCloseChoice.Save);
        save.Classes.Add("accent");
        var cancel = Choice(cancelLabel, DocumentCloseChoice.Cancel);
        var actions = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { save, Choice(discardLabel, DocumentCloseChoice.Discard), cancel },
        };
        Grid.SetRow(actions, 1);
        Content = new Grid
        {
            Margin = new Thickness(16), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8,
            Children =
            {
                new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap },
                },
                actions,
            },
        };
        Loaded += (_, _) => cancel.Focus();
    }
}
