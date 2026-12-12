using System.Windows.Input;

namespace Overture.Desktop.Capture;

internal sealed record CaptureCommands(
    ICommand CopyAddress,
    ICommand TestCapture,
    ICommand ToggleRecording,
    ICommand OpenSettings,
    ICommand ApplyPort,
    ICommand OpenWindowsProxySettings,
    ICommand OpenLogFolder,
    CopyCommands Copy,
    ICommand Share,
    ICommand StopSharing);
