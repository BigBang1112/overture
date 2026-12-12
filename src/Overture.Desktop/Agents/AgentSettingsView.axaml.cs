using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Microsoft.Extensions.Logging.Abstractions;

namespace Overture.Desktop.Agents;

public sealed partial class AgentSettingsView : UserControl
{
    private readonly ILogger _logger;

    public AgentSettingsView()
    {
        InitializeComponent();
        _logger = (Application.Current as App)?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
        CopyClaudeCodeSetupButton.Click += (_, _) => CopyAsync(ClaudeCodeSetupText.Text).Forget(_logger);
        CopyJsonSetupButton.Click += (_, _) => CopyAsync(JsonSetupText.Text).Forget(_logger);
    }

    private async Task CopyAsync(string? text)
    {
        if (text is not null && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
