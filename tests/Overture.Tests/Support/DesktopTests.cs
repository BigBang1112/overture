using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Overture.Contracts;

namespace Overture.Tests.Support;

internal static class DesktopTests
{
    /// <summary>
    /// Desktop tests share the session's data folder, where the desktop keeps its settings, so they run one at a
    /// time.
    /// </summary>
    public const string Key = "desktop";

    public static void Click(Window window, string name)
    {
        var button = window.FindControl<Button>(name) ?? throw new InvalidOperationException($"{name} was not found.");
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
        {
            throw new InvalidOperationException($"{name} can't be clicked.");
        }

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>
    /// Starts the desktop from fresh settings on a free port, so tests never take Overture's default port from a
    /// copy the developer is running.
    /// </summary>
    public static void UseFreshSettings()
    {
        var data = OvertureDirectories.Data;
        if (Directory.Exists(data))
        {
            Directory.Delete(data, recursive: true);
        }

        Directory.CreateDirectory(data);
        File.WriteAllText(
            Path.Combine(data, "settings.json"),
            JsonSerializer.Serialize(new { proxyPort = FreePort() }));
    }

    /// <summary>A loopback port that was free a moment ago.</summary>
    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
