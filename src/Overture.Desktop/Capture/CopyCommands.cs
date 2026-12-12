using System.Windows.Input;

namespace Overture.Desktop.Capture;

/// <summary>The Copy menu's commands, which act on the selected request.</summary>
internal sealed record CopyCommands(
    ICommand Url,
    ICommand RawRequest,
    ICommand RawResponse,
    ICommand Curl,
    ICommand RedactedSummary);
