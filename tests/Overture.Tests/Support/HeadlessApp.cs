using Avalonia;
using Avalonia.Headless;
using Overture.Desktop;

namespace Overture.Tests.Support;

internal static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
