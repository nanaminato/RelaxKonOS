using System.ComponentModel;

namespace RelaxKonOS.ManagedRuntimes;

public static class WindowsFileProtection
{
    // ERROR_VIRUS_INFECTED and ERROR_VIRUS_DELETED. File I/O carries an
    // HRESULT, whereas CreateProcess exposes the native error directly.
    public static bool Blocked(Exception error) => OperatingSystem.IsWindows() && error switch
    {
        Win32Exception native => native.NativeErrorCode is 225 or 226,
        IOException io => io.HResult is unchecked((int)0x800700E1) or unchecked((int)0x800700E2),
        _ => false
    };
}
