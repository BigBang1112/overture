using Avalonia.Controls;

namespace Overture.Desktop.Resend;

/// <summary>Edits a captured request and returns it checked and ready to send, or null to cancel.</summary>
public sealed partial class ResendDialog : Window
{
    private readonly ResendDraft? _draft;

    public ResendDialog()
    {
        InitializeComponent();
        SendButton.Click += (_, _) => Send();
        CancelResendButton.Click += (_, _) => Close(null);
    }

    internal ResendDialog(ResendDraft draft)
        : this()
    {
        _draft = draft;
        MethodBox.Text = draft.Method;
        UrlBox.Text = draft.Url;
        HeadersBox.Text = draft.HeadersText;
        BodyBox.Text = draft.BodyText;
        BodyBox.IsVisible = draft.BodyText is not null;
        BodyNoteText.Text = draft.BodyNote;
        BodyNoteText.IsVisible = draft.BodyNote is not null;
        SendButton.IsEnabled = draft.CanSend;
        if (draft.BodyText is null)
        {
            // Without a body to edit, the headers get the room.
            Layout.RowDefinitions[4].Height = GridLength.Auto;
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        UrlBox.Focus();
    }

    private void Send()
    {
        if (_draft is null)
        {
            return;
        }

        var failure = ResendEdit.TryCreate(
            _draft, MethodBox.Text ?? string.Empty, UrlBox.Text ?? string.Empty, HeadersBox.Text ?? string.Empty,
            BodyBox.Text, out var edit);
        ErrorText.Text = failure;
        ErrorText.IsVisible = failure is not null;
        if (edit is not null)
        {
            Close(edit);
        }
    }
}
