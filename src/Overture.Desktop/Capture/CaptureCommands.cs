using System.Windows.Input;

namespace Overture.Desktop.Capture;

/// <summary>The commands that act on the selected requests, in the request list's menu and beside the inspector.</summary>
internal sealed record CaptureCommands(
    CopyCommands Copy,
    ICommand Share,
    ICommand StopSharing,
    ICommand Resend,
    ICommand ExportHar);
