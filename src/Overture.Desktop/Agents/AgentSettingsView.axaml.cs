using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Overture.Desktop.Agents;

public sealed partial class AgentSettingsView : UserControl
{
    private readonly ILogger _logger;

    public AgentSettingsView()
    {
        InitializeComponent();
        _logger = App.CurrentLogger;
        CopyHelperPathButton.Click += (_, _) => CopyAsync(HelperPathText.Text).Forget(_logger);
        CopyJsonSetupButton.Click += (_, _) => CopyAsync(JsonSetupText.Text).Forget(_logger);
    }

    private async Task CopyAsync(string? text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (text is not null && clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
