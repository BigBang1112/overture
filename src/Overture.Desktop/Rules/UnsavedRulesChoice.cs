namespace Overture.Desktop.Rules;

/// <summary>What to do with an edited rules script when the window closes.</summary>
internal enum UnsavedRulesChoice
{
    /// <summary>Keep the window open; also the answer when the dialog is closed without a choice.</summary>
    Cancel,
    Save,
    Discard
}
