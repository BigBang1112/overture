using Avalonia;
using Velopack;

namespace Overture.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // First: the installer and updater start the app to run its install, update, and uninstall steps, and this
        // runs them and exits. Started any other way, it returns at once.
        VelopackApp.Build().Run();

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
    }
}
