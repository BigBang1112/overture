using Avalonia.Controls;

namespace Overture.Desktop.Sharing;

/// <summary>Shows a redacted summary and what was redacted, and returns the text to copy, or null to cancel.</summary>
public sealed partial class RedactedSummaryDialog : Window
{
    public RedactedSummaryDialog()
    {
        InitializeComponent();
        CopySummaryButton.Click += (_, _) => Close(SummaryBox.Text ?? string.Empty);
        CancelSummaryButton.Click += (_, _) => Close(null);
    }

    internal RedactedSummaryDialog(string summary, RedactionReport report)
        : this()
    {
        SummaryBox.Text = summary;
        ReportText.Text = report.Describe();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        CopySummaryButton.Focus();
    }
}
