using Avalonia.Controls;

namespace Overture.Desktop.Rules;

/// <summary>
/// Shows a proposed rules script as changes to the saved one. Returns true to apply it, false to discard it, or null
/// to decide later.
/// </summary>
public sealed partial class RulesProposalDialog : Window
{
    public RulesProposalDialog()
    {
        InitializeComponent();
        ApplyProposalButton.Click += (_, _) => Close(true);
        DiscardProposalButton.Click += (_, _) => Close(false);
        DecideLaterButton.Click += (_, _) => Close(null);
    }

    internal RulesProposalDialog(RulesProposal proposal, string savedScript, bool hasUnsavedEdits, bool rulesEnabled)
        : this()
    {
        SummaryText.Text = proposal.Summary;
        DiffList.ItemsSource = LineDiff.Compare(savedScript, proposal.Script);
        UnsavedEditsNote.IsVisible = hasUnsavedEdits;
        RulesOffNote.IsVisible = !rulesEnabled;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // Nothing applies by pressing Enter: the user chooses on purpose.
        DecideLaterButton.Focus();
    }
}
