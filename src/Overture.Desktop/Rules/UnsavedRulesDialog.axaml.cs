using Avalonia.Controls;

namespace Overture.Desktop.Rules;

/// <summary>Asks whether to save the edited rules script before the window closes.</summary>
public sealed partial class UnsavedRulesDialog : Window
{
    public UnsavedRulesDialog()
    {
        InitializeComponent();
        SaveAndCloseButton.Click += (_, _) => Close(UnsavedRulesChoice.Save);
        DiscardAndCloseButton.Click += (_, _) => Close(UnsavedRulesChoice.Discard);
        CancelCloseButton.Click += (_, _) => Close(UnsavedRulesChoice.Cancel);
    }
}
