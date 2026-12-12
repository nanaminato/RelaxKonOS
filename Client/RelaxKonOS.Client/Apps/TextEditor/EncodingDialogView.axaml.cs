using Avalonia.Controls;

namespace RelaxKonOS.Client.Apps.TextEditor;

public partial class EncodingDialogView : UserControl
{
    public EncodingDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (Encodings.SelectedIndex < 0) return;
            Encodings.ScrollIntoView(Encodings.SelectedIndex);
            Encodings.UpdateLayout();
            Encodings.ContainerFromIndex(Encodings.SelectedIndex)?.Focus();
        };
    }
}
