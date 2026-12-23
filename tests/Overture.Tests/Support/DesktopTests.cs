using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Overture.Contracts;
using Overture.Desktop.Views;

namespace Overture.Tests.Support;

internal static class DesktopTests
{
    /// <summary>
    /// Desktop tests run one at a time: Avalonia's headless platform belongs to the whole process and its UI thread,
    /// so a second session started meanwhile fails. They also share the data folder <see cref="Data"/>.
    /// </summary>
    public const string Key = "desktop";

    /// <summary>The data folder of windows that tests open.</summary>
    public static DataFolder Data { get; } = new(Path.Combine(TestEnvironment.Root, "data"));

    public static void Click(Control root, string name)
    {
        var button = Find<Button>(root, name);
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
        {
            throw new InvalidOperationException($"{name} can't be clicked.");
        }

        if (ControlAutomationPeer.CreatePeerForElement(button) is not IInvokeProvider invoker)
        {
            throw new InvalidOperationException($"{name} has no automation invoke action.");
        }

        invoker.Invoke();
    }

    public static T Find<T>(Control root, string name)
        where T : Control
    {
        return root.FindControl<T>(name) ??
            root.GetLogicalDescendants().OfType<T>().FirstOrDefault(control => control.Name == name) ??
            root.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name) ??
            throw new InvalidOperationException($"{name} was not found.");
    }

    /// <summary>
    /// Starts the desktop from fresh settings on a free port, so tests never take Overture's default port from a
    /// copy the developer is running.
    /// </summary>
    public static void UseFreshSettings()
    {
        if (Directory.Exists(Data.Root))
        {
            Directory.Delete(Data.Root, recursive: true);
        }

        Directory.CreateDirectory(Data.Root);
        File.WriteAllText(Data.Settings, JsonSerializer.Serialize(new { proxyPort = FreePort() }));
    }

    /// <summary>
    /// Waits until the window's proxy listens, and returns its URL. The saved port was free when the test picked it,
    /// but tests running meanwhile can take it; then this picks another, as a user would, rather than wait for a
    /// proxy that has already stopped.
    /// </summary>
    public static async Task<string> WaitUntilListeningAsync(MainWindow window, CancellationToken cancellationToken)
    {
        var proxy = window.Model.Proxy;
        int? port = null;
        for (var attempt = 1; ; attempt++)
        {
            // A failure counts once the run on the chosen port has begun, not the one it replaced.
            while (proxy.ProxyAddress is null && !(proxy.HasListenFailure && (port is null || proxy.Port == port)))
            {
                await Task.Delay(20, cancellationToken);
            }

            var address = proxy.ProxyAddress;
            if (address is not null)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
                return address;
            }

            if (attempt == 3)
            {
                throw new InvalidOperationException($"The proxy didn't listen after {attempt} ports: {proxy.ListeningText}");
            }

            port = FreePort();
            window.Session.ChangePort(port.Value);
        }
    }

    /// <summary>A loopback port that was free a moment ago.</summary>
    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
