using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Overture.Contracts.Ipc.Commands;
using Overture.Desktop.Capture;
using Overture.Desktop.Views;

namespace Overture.Desktop.Proxy;

/// <summary>What the user can do with the proxy from the Capture toolbar and Settings. Each action says what it did in the window's notice.</summary>
/// <param name="window">The window whose clipboard and launcher the actions use.</param>
/// <param name="cancellationToken">Canceled when the window closes.</param>
internal sealed class ProxyActions(
    TopLevel window, MainViewModel model, ProxySession session, ProxyConnection connection, ILogger logger, CancellationToken cancellationToken)
{
    public ProxyCommands Commands => field ??= new ProxyCommands(
        new UiCommand(() => CopyAddressAsync().Forget(logger)),
        new UiCommand(() => TestCaptureAsync().Forget(logger)),
        new UiCommand(() => ToggleRecordingAsync().Forget(logger)),
        new UiCommand(ApplyPort),
        new UiCommand(() => OpenWindowsProxySettingsAsync().Forget(logger)));

    /// <summary>Sends one request through the proxy to the built-in sample server and reports the outcome.</summary>
    public async Task TestCaptureAsync()
    {
        var proxy = model.Proxy;
        var address = proxy.ProxyAddress;
        var samplePort = proxy.SamplePort;
        if (address is null || samplePort is null)
        {
            model.Notice = "The proxy is not listening yet.";
            return;
        }

        model.Notice = "Sending a test request…";
        model.Notice = await TestCapture.SendAsync(new Uri(address), samplePort.Value, proxy.IsRecording, logger, cancellationToken);
    }

    private async Task CopyAddressAsync()
    {
        var clipboard = window.Clipboard;
        if (model.Proxy.ProxyAddress is null || clipboard is null)
        {
            return;
        }

        var url = $"{Uri.UriSchemeHttp}://{model.Proxy.ProxyEndpoint}";
        await clipboard.SetTextAsync(url);
        model.Notice = $"Copied {url}.";
    }

    /// <summary>Pauses or resumes recording; forwarding continues either way.</summary>
    private async Task ToggleRecordingAsync()
    {
        await connection.SendAsync(new SetRecording(!model.Proxy.IsRecording), cancellationToken);
    }

    private void ApplyPort()
    {
        if (int.TryParse(model.Proxy.PortText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            session.ChangePort(port);
        }
        else
        {
            model.Proxy.PortError = ProxySession.InvalidPort;
        }
    }

    private async Task OpenWindowsProxySettingsAsync()
    {
        if (OperatingSystem.IsWindows() &&
            !await window.Launcher.LaunchUriAsync(new Uri("ms-settings:network-proxy")))
        {
            model.Notice = "Could not open Windows proxy settings. In Windows Settings, go to Network & internet → Proxy.";
        }
    }
}
