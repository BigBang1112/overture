using Avalonia.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Agents;

namespace Overture.Desktop.Sharing;

/// <summary>
/// Shares selected requests with agents: the user picks how much agents see and previews what they get. Returns the
/// choice, or null to cancel.
/// </summary>
public sealed partial class ShareDialog : Window
{
    private readonly Func<AgentDetail, Task<string>>? _preview;
    private readonly ILogger _logger = NullLogger.Instance;
    private int _previewVersion;

    public ShareDialog()
    {
        InitializeComponent();
        ConfirmShareButton.Click += (_, _) => Close(new ShareChoice(Detail, AccessOffPanel.IsVisible && AllowSharedAccessBox.IsChecked == true));
        CancelShareButton.Click += (_, _) => Close(null);
        foreach (var option in new[] { ShareSummary, ShareHeaders, ShareBodies })
        {
            option.IsCheckedChanged += (_, _) =>
            {
                if (option.IsChecked == true)
                {
                    RefreshPreviewAsync().Forget(_logger);
                }
            };
        }
    }

    /// <param name="count">How many requests are shared.</param>
    /// <param name="previewTarget">The request the preview shows, as method and URL.</param>
    /// <param name="preview">What agents get for that request in a given detail.</param>
    internal ShareDialog(
        int count, string previewTarget, AgentAccess access, AgentDetail detailForAll, AgentDetail? current,
        Func<AgentDetail, Task<string>> preview, ILogger logger)
        : this()
    {
        _preview = preview;
        _logger = logger;
        ShareHeading.Text = count == 1 ? "Share 1 request with agents" : $"Share {count} requests with agents";
        PreviewLabel.Text = count == 1
            ? $"What agents get for {previewTarget}"
            : $"What agents get for {previewTarget}, and likewise for the others";
        AccessOffPanel.IsVisible = access == AgentAccess.None;
        AccessAllNote.IsVisible = access == AgentAccess.All;
        AccessAllNote.Text =
            $"Agents already see every request with {Describe(detailForAll)}. Sharing shows these with more detail if you choose more here.";
        (current switch
        {
            AgentDetail.Headers => ShareHeaders,
            AgentDetail.HeadersAndBodies => ShareBodies,
            _ => ShareSummary
        }).IsChecked = true;
    }

    private AgentDetail Detail => ShareBodies.IsChecked == true
        ? AgentDetail.HeadersAndBodies
        : ShareHeaders.IsChecked == true ? AgentDetail.Headers : AgentDetail.Summary;

    private static string Describe(AgentDetail detail)
    {
        return detail switch
        {
            AgentDetail.Headers => "the summary and headers",
            AgentDetail.HeadersAndBodies => "headers and text bodies",
            _ => "the method, URL, status, and timings"
        };
    }

    private async Task RefreshPreviewAsync()
    {
        if (_preview is null)
        {
            return;
        }

        // A slower earlier preview never replaces a later one.
        var version = ++_previewVersion;
        var text = await _preview(Detail);
        if (version == _previewVersion)
        {
            PreviewBox.Text = text;
        }
    }
}
