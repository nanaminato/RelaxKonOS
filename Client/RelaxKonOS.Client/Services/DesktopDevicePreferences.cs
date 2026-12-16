using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Services;

/// <summary>Non-sensitive device choices; never included in workspace preference payloads.</summary>
public sealed class DesktopDevicePreferences : ObservableObject, IAccessibilityPreferences, IDailySettingsPreferences
{
    public static readonly int[] ScaleChoices = [100, 125, 150, 175, 200];
    private readonly string _path;
    private readonly string _lockName;
    private string? _fingerprint;
    public long Revision { get; private set; }
    public bool WriteBlocked { get; private set; }
    public DesktopDeviceOptions Value { get; private set; } = new();
    public bool SaveFailed { get; private set; }
    public event EventHandler? Changed;

    DailySettingsOptions IDailySettingsPreferences.DailySettings
    {
        get => new(Value.NotificationsEnabled, Value.DoNotDisturb, Value.RestoreTerminals, Value.KeepConnectionBarVisible);
        set => Update(current => current with
        {
            NotificationsEnabled = value.NotificationsEnabled,
            DoNotDisturb = value.DoNotDisturb,
            RestoreTerminals = value.RestoreTerminals,
            KeepConnectionBarVisible = value.KeepConnectionBarVisible,
        });
    }

    bool IDailySettingsPreferences.OpenTerminalOnSshLogin
    {
        get => Value.OpenTerminalOnSshLogin;
        set => Update(current => current with { OpenTerminalOnSshLogin = value });
    }

    IReadOnlyList<int> IAccessibilityPreferences.ScaleChoices => ScaleChoices;
    AccessibilityOptions IAccessibilityPreferences.Accessibility
    {
        get => new(Value.InterfaceScale, Value.ReducedMotion, Value.HighContrast);
        set => Update(current => current with
        {
            InterfaceScale = value.InterfaceScale,
            ReducedMotion = value.ReducedMotion,
            HighContrast = value.HighContrast,
        });
    }

    public DesktopDevicePreferences() : this(Path.Combine(ClientDataPaths.Root, "desktop-device.json")) { }

    public DesktopDevicePreferences(string path)
    {
        _path = Path.GetFullPath(path);
        var key = OperatingSystem.IsWindows() ? _path.ToUpperInvariant() : _path;
        _lockName = "RelaxKonOS.Device." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        try
        {
            var content = File.ReadAllBytes(_path);
            var loaded = JsonSerializer.Deserialize<DesktopDeviceOptions>(content, new JsonSerializerOptions
            {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            });
            if (loaded is null || loaded.PinnedSettings is null || !Equivalent(loaded, Normalize(loaded)))
                throw new JsonException("Invalid device preferences.");
            Value = loaded;
            _fingerprint = Convert.ToHexString(SHA256.HashData(content));
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            WriteBlocked = true;
        }
    }

    public void SetPagePinned(string route, bool pinned)
    {
        if (!PinnableRoutes.Contains(route)) return;
        Update(p => p with
        {
            PinnedSettings = pinned ? p.PinnedSettings.Append(route).ToArray()
                : p.PinnedSettings.Where(item => item != route).ToArray()
        });
    }

    public void Update(Func<DesktopDeviceOptions, DesktopDeviceOptions> edit)
    {
        if (WriteBlocked) return;
        var next = Normalize(edit(Value));
        if (Equivalent(next, Value)) return;
        SaveCore(next);
        if (!WriteBlocked)
        {
            Value = next;
            Revision++;
        }
        OnPropertyChanged(string.Empty);
        if (!WriteBlocked) Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool Equivalent(DesktopDeviceOptions a, DesktopDeviceOptions b) =>
        a with { PinnedSettings = b.PinnedSettings } == b && a.PinnedSettings.SequenceEqual(b.PinnedSettings);

    private bool MatchesBaseline()
    {
        try
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_path))) == _fingerprint;
        }
        catch (FileNotFoundException) { return _fingerprint is null; }
        catch (DirectoryNotFoundException) { return _fingerprint is null; }
    }

    public void Save()
    {
        if (WriteBlocked) return;
        SaveCore(Value);
        OnPropertyChanged(string.Empty);
    }

    private void SaveCore(DesktopDeviceOptions next)
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var writer = new Mutex(false, _lockName);
            try
            {
                if (!writer.WaitOne(TimeSpan.Zero)) { SaveFailed = true; return; }
            }
            catch (AbandonedMutexException) { /* Ownership transferred. Recheck the file below. */ }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(next);
                File.WriteAllBytes(temporary, bytes);
                if (!MatchesBaseline())
                {
                    WriteBlocked = true;
                    SaveFailed = false;
                    return;
                }
                File.Move(temporary, _path, overwrite: _fingerprint is not null);
                _fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
                SaveFailed = false;
            }
            finally { writer.ReleaseMutex(); }
        }
        catch (IOException) { SaveFailed = true; }
        catch (UnauthorizedAccessException) { SaveFailed = true; }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static DesktopDeviceOptions Normalize(DesktopDeviceOptions value) => value with
    {
        InterfaceScale = ScaleChoices.Contains(value.InterfaceScale) ? value.InterfaceScale : 100,
        TerminalVtEngine = value.TerminalVtEngine is "Auto" or "Managed" or "Native" ? value.TerminalVtEngine : "Auto",
        PinnedSettings = (value.PinnedSettings ?? []).Where(PinnableRoutes.Contains).Distinct().ToArray()
    };

    public static readonly HashSet<string> PinnableRoutes = new(StringComparer.Ordinal)
    {
        "system", "network", "personalization", "personalization/colors", "personalization/style",
        "personalization/layout", "personalization/background", "apps", "default-apps", "account-security",
        "time-language", "developer", "accessibility", "system/preferences"
    };
}

public sealed record DesktopDeviceOptions
{
    public string TerminalVtEngine { get; init; } = "Auto";
    public int InterfaceScale { get; init; } = 100;
    public bool ReducedMotion { get; init; }
    public bool HighContrast { get; init; }
    public bool NotificationsEnabled { get; init; } = true;
    public bool DoNotDisturb { get; init; }
    public bool RestoreTerminals { get; init; } = true;
    public bool OpenTerminalOnSshLogin { get; init; } = true;
    public bool KeepConnectionBarVisible { get; init; }
    public string[] PinnedSettings { get; init; } = [];
}
