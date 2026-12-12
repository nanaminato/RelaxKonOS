using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace RelaxKonOS.Client.Apps.Explorer.Dialogs;

public partial class TextInputDialogView : UserControl
{
    public TextInputDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            var name = InputBox.Text ?? string.Empty;
            var dot = DataContext is TextInputDialogViewModel { SelectFileStem: true } ? name.LastIndexOf('.') : -1;
            InputBox.SelectionStart = 0;
            InputBox.SelectionEnd = dot > 0 && dot < name.Length - 1 ? dot : name.Length;
        };
        InputBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || DataContext is not TextInputDialogViewModel vm) return;
            e.Handled = true;
            if (vm.ConfirmCommand.CanExecute(null)) vm.ConfirmCommand.Execute(null);
        };
        Problem.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || !Problem.IsVisible) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!Problem.IsEffectivelyVisible) return;
                InputBox.Focus();
                Problem.BringIntoView();
            }, DispatcherPriority.Loaded);
        };
    }
}
