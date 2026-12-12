using Avalonia.Controls;

namespace RelaxKonOS.App.CodeEditor;

public partial class CodeEditorSettingsView : UserControl
{
    public CodeEditorSettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => FontSizePicker.Focus();
    }
}
