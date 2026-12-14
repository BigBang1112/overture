using System.Windows.Input;

namespace Overture.Desktop.Proxy;

/// <summary>The proxy's commands in the Capture toolbar and in Settings.</summary>
internal sealed record ProxyCommands(
    ICommand CopyAddress,
    ICommand TestCapture,
    ICommand ToggleRecording,
    ICommand ApplyPort,
    ICommand OpenWindowsProxySettings);
