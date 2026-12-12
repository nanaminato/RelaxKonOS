using RelaxKonOS.UI.ServerInstallation;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.WindowManager;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

internal static class InstallationWizardDialogChecks
{
    public static void Run()
    {
        var center = new ServerCenterViewModel(null!, null!, null!, null!, null!, null!, null!,
            new LoginLocalizationService(new LocalLanguageStore()));
        foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
        {
            // Avoid SetLanguage: it would overwrite the user's persisted sign-in language.
            var labels = new LoginLocalizationService(new LocalLanguageStore());
            typeof(LoginLocalizationService).GetField("_currentLanguage",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(labels, language);
            var localized = new ServerCenterViewModel(null!, null!, null!, null!, null!, null!, null!, labels);
            CheckStepValidation(localized, language);
        }
        var manager = new WindowManagerService();
        manager.Attach(new Canvas { Width = 1000, Height = 700 });
        var owner = manager.Create(new WindowCreateOptions(new("test.installation"), "Owner", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        ModalDialog<bool>? handle = null;
        ServerInstallationWizardViewModel? wizard = null;
        var result = manager.ShowDialogAsync<bool>(owner, "Install", dialog =>
        {
            handle = dialog;
            wizard = new(center, () => dialog.Close(true),
                async () => { await dialog.CancelAsync(); return dialog.Result.IsCompleted; },
                () => Task.FromResult<string?>(null), () => Task.CompletedTask, _ => Task.FromResult(true));
            return RelaxKonOS.Client.Apps.ServerCenter.ServerCenterHostWorkspace.CreateInstallationWizard(dialog, wizard,
                (_, _, _) => throw new InvalidOperationException("Draft cancellation should not open a file picker."));
        });
        Check(!wizard!.HasDraftChanges, "Default installation options are not an edited draft.");
        wizard.ServerPortText = "invalid";
        Check(wizard.HasDraftChanges, "Invalid input still participates in the draft comparison.");
        wizard.SudoPassword = "temporary";
        wizard.CertificatePassword = "certificate";
        var cancel = wizard.CancelCommand.ExecuteAsync(null);
        Confirmation(manager).NoCommand.Execute(null);
        PumpUntil(() => cancel.IsCompleted && manager.Windows.Count == 2);
        Check(!result.IsCompleted && wizard.SudoPassword == "temporary" && wizard.CertificatePassword == "certificate",
            "Canceling discard retains the installation draft and passwords.");
        wizard.IsBusy = true;
        manager.Close(handle!.Window!);
        wizard.CancelCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!result.IsCompleted && manager.Windows.Count == 2, "Busy installation rejects both page cancellation and window close.");
        wizard.IsBusy = false;
        cancel = wizard.CancelCommand.ExecuteAsync(null);
        Confirmation(manager).YesCommand.Execute(null);
        PumpUntil(() => cancel.IsCompleted && manager.Windows.Count == 1 && wizard.CertificatePassword.Length == 0);
        Check(result.IsCompleted && !result.Result && wizard.SudoPassword.Length == 0,
            "Confirmed discard returns cancellation and clears passwords after closing.");
        manager.Close(owner);
        Console.WriteLine("Installation wizard dialog checks passed.");
    }
    private static void CheckStepValidation(ServerCenterViewModel center, string language)
    {
        var wizard = new ServerInstallationWizardViewModel(center, () => { }, () => Task.FromResult(false),
            () => Task.FromResult<string?>(null), () => Task.CompletedTask,
            _ => throw new InvalidOperationException("Validation must not submit an installation."));
        var view = new ServerInstallationWizardView(wizard, (_, _, _) => throw new InvalidOperationException());
        var window = new Window { Width = 620, Height = 460, Content = view };
        window.Show();
        void Next()
        {
            wizard.MoveNextCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        void Invalid(string field)
        {
            Next();
            Check(wizard.HasError && view.FindControl<Control>(field)!.IsFocused,
                "Validation must point to " + field + " without leaving the step.");
        }
        try
        {
            void Capture(string step)
            {
                window.Width = 320;
                window.Height = 460;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var actions = view.FindControl<WrapPanel>("Actions")!;
                Check(actions.Bounds.Width <= 288 && actions.Bounds.Height is > 0 and < 100,
                    "Compact navigation fits the window at " + step);
                var directory = Path.Combine(AppContext.BaseDirectory, "preview-qa", "server-center");
                Directory.CreateDirectory(directory);
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(320, 460));
                frame.Render(window);
                frame.Save(Path.Combine(directory, "wizard-" + step + "-" + language + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Capture("source");
            wizard.SelectedSource = wizard.Sources.Single(option => option.Source == RelaxKonOS.Protocol.ServerCenter.ServerPackageSourceKind.DirectUrl);
            wizard.PackageUri = "http://example.test/file.zip";
            Invalid("UrlInput");
            var urlMessage = wizard.ErrorMessage;
            wizard.PackageUri = "https://example.test/file.zip";
            Check(!wizard.HasError, "Editing the rejected field clears its stale error.");
            Invalid("DigestInput");
            Check(wizard.ErrorMessage != urlMessage, "URL and digest errors must be distinct.");
            wizard.PackageDigest = new string('a', 64);
            Next();
            Check(wizard.IsModeStep && !wizard.HasError, "A corrected source advances to mode selection.");
            wizard.SelectedMode = wizard.Modes.Single(option => option.Mode == RelaxKonOS.Protocol.ServerCenter.ServerInstallMode.WindowsSystem);
            wizard.SelectedNetwork = wizard.Networks[1];
            wizard.AddFirewallRule = true;
            wizard.GuardianEnabled = false;
            wizard.ServerPortText = "65536";
            Invalid("PortInput");
            Capture("port");
            wizard.ServerPortText = "5001";
            wizard.SelectedCertificateMode = wizard.CertificateModes[1];
            Invalid("ChooseCertificateButton");
            wizard.SetCertificate("certificate.pfx");
            wizard.CertificatePassword = "temporary";
            wizard.SelectedCertificateFormat = wizard.CertificateFormats.Single(format => format.Format == ServerCertificateFormat.Pem);
            Check(!wizard.HasCertificate && wizard.CertificatePassword.Length == 0, "A PFX file and secret cannot carry into PEM mode.");
            wizard.SetCertificate("certificate.pem");
            Invalid("ChoosePrivateKeyButton");
            wizard.SetCertificatePrivateKey("certificate.key");
            Next();
            Check(wizard.IsReviewStep && !wizard.HasError && view.FindControl<ScrollViewer>("StepScroll")!.Offset.Y == 0,
                "A valid certificate advances to the beginning of review.");
            Capture("review");
            var (yes, no) = language switch { "zh-CN" => ("是", "否"), "ja-JP" => ("はい", "いいえ"), _ => ("Yes", "No") };
            Check(wizard.AdvancedReviewText.Contains($"{wizard.FirewallChoiceText} · {yes}")
                && wizard.AdvancedReviewText.Contains($"{wizard.GuardianChoiceText} · {no}"),
                "Review renders both states in " + language);
            var install = wizard.InstallText;
            var title = wizard.StepTitle;
            wizard.IsUpgrade = true;
            Check(wizard.StepTitle != title && wizard.InstallText != install, "Existing installations show an update action in " + language);
            wizard.IsUpgrade = false;
            var review = view.FindControl<Grid>("ReviewFields")!;
            Check(review.ColumnDefinitions.Count == 1 && !wizard.AdvancedReviewText.Contains("True")
                && !wizard.AdvancedReviewText.Contains("False"), "Compact review stacks facts and uses translated choices.");
            window.Width = 720;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(review.ColumnDefinitions.Count == 2, "Review restores the wide layout.");
            wizard.MoveBackCommand.Execute(null);
            Check(wizard.IsModeStep && wizard.HasCertificate && wizard.ServerPortText == "5001",
                "Back retains the corrected inputs.");
        }
        finally { window.Close(); }
    }

    private static ConfirmDialogViewModel Confirmation(WindowManagerService manager)
        => (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
    private static void PumpUntil(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 2000))
            throw new Exception("Wizard modal transition did not complete.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
