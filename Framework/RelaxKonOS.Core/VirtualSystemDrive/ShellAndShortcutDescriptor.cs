namespace RelaxKonOS.Core.VirtualSystemDrive;

public sealed record ShellDescriptor(int SchemaVersion, string Id, string DisplayName,
    string? PreviewPath = null, IReadOnlyList<string>? Features = null);

public enum RelaxKonOsShortcutKind
{
    Application,
    RemoteFile,
    RemoteFolder,
    Script,
    Uri,
}

/// <summary>Persisted desktop link. Target interpretation belongs exclusively to the Host router.</summary>
public sealed record RelaxKonOsShortcut(int SchemaVersion, string Id, string DisplayName,
    RelaxKonOsShortcutKind Kind, string Target, ApplicationDescriptorIcon? Icon = null);

/// <summary>Pure validation; shortcut payloads never carry local paths, command lines, or grants.</summary>
public static class RelaxKonOsShortcutValidator
{
    public const int CurrentSchemaVersion = 1;

    public static DescriptorValidationResult Validate(RelaxKonOsShortcut? shortcut)
    {
        if (shortcut is null) return DescriptorValidationResult.Invalid(VirtualSystemDriveProblemCode.ShortcutInvalid);
        if (shortcut.SchemaVersion != CurrentSchemaVersion || !Guid.TryParse(shortcut.Id, out _)
            || string.IsNullOrWhiteSpace(shortcut.DisplayName) || string.IsNullOrWhiteSpace(shortcut.Target))
            return DescriptorValidationResult.Invalid(VirtualSystemDriveProblemCode.ShortcutInvalid);

        return shortcut.Kind switch
        {
            RelaxKonOsShortcutKind.Application when ApplicationDescriptorValidator.IsValidAppId(shortcut.Target)
                => DescriptorValidationResult.Valid,
            RelaxKonOsShortcutKind.Script when ApplicationDescriptorValidator.IsSafeRelativePath(shortcut.Target)
                && shortcut.Target.StartsWith("Scripts/", StringComparison.Ordinal)
                => DescriptorValidationResult.Valid,
            RelaxKonOsShortcutKind.Uri when Uri.TryCreate(shortcut.Target, UriKind.Absolute, out var uri)
                && uri.Scheme.Equals("relaxkonos", StringComparison.OrdinalIgnoreCase)
                => DescriptorValidationResult.Valid,
            RelaxKonOsShortcutKind.RemoteFile or RelaxKonOsShortcutKind.RemoteFolder when IsRemotePath(shortcut.Target)
                => DescriptorValidationResult.Valid,
            _ => DescriptorValidationResult.Invalid(VirtualSystemDriveProblemCode.ShortcutInvalid),
        };
    }

    private static bool IsRemotePath(string path) => !path.Contains('\0') && !path.Contains('\\')
        && !path.Contains("://", StringComparison.Ordinal) && !path.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
}
