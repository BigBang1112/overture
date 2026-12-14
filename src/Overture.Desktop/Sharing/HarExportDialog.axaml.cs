using Avalonia.Controls;

namespace Overture.Desktop.Sharing;

/// <summary>Shows what a HAR export redacted and left out, and returns whether to go on and save it.</summary>
public sealed partial class HarExportDialog : Window
{
    public HarExportDialog()
    {
        InitializeComponent();
        SaveHarButton.Click += (_, _) => Close(true);
        CancelHarButton.Click += (_, _) => Close(false);
    }

    internal HarExportDialog(HarFile har)
        : this()
    {
        ContentsText.Text = (har.Entries.Count == 1 ? "1 request" : $"{har.Entries.Count} requests") +
            " will be saved as a HAR file, which browser developer tools and other HTTP tools can open.";
        ReportText.Text = har.Report.Describe();
        LeftOutText.Text = LeftOut(har);
        LeftOutText.IsVisible = LeftOutText.Text.Length > 0;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        SaveHarButton.Focus();
    }

    private static string LeftOut(HarFile har)
    {
        var lines = new List<string>();
        if (har.TunnelsLeftOut > 0)
        {
            lines.Add(har.TunnelsLeftOut == 1
                ? "1 tunnel is left out, because it has no HTTP messages Overture could read."
                : $"{har.TunnelsLeftOut} tunnels are left out, because they have no HTTP messages Overture could read.");
        }

        if (har.BodiesLeftOut > 0)
        {
            lines.Add((har.BodiesLeftOut == 1 ? "1 body is" : $"{har.BodiesLeftOut} bodies are") +
                " left out, because Overture can't check them for secrets, such as binary or very large bodies. " +
                "The file's comments say why for each one.");
        }

        return string.Join('\n', lines);
    }
}
