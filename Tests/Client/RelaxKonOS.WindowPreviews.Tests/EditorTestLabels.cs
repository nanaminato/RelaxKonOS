using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.App.CodeEditor;
using RelaxKonOS.App.Git;
using RelaxKonOS.Client.Services;

internal static class EditorTestLabels
{
    private static LocalizationService Language => RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>();

    internal static string Editor(string key) => CodeEditorLocalization.Resolve(Language, key);
    internal static string Git(string key) => GitLocalization.Resolve(Language, key);
}
