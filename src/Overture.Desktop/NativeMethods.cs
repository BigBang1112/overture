using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Overture.Desktop;

internal static class NativeMethods
{
    private const int AnyProcess = -1;

    /// <summary>
    /// Lets another process bring its window to the front. Windows grants this only to the app the user is working
    /// with, which can pass it on.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void AllowAnyProcessToTakeForeground()
    {
        // Without the right, Windows flashes the taskbar button instead, which still works.
        _ = AllowSetForegroundWindow(AnyProcess);
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
