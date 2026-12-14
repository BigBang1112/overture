using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class PayloadEditorTests
{
    [Test]
    public async Task CopyingALongLineGivesTheTextWithoutTheAddedBreaks(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(VerifyAsync, cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task TheFilterTextIsMarkedInTextAndBodiesScrollToIt(CancellationToken cancellationToken)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(VerifyMarksAsync, cancellationToken);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyMarksAsync()
    {
        var header = new SelectableTextBlock();
        SearchHighlight.SetText(header, "Bearer TOKEN-1 and token-2");
        var payload = string.Join('\n', Enumerable.Range(1, 1000).Select(number => number == 700 ? "\"id\": \"token-3\"" : $"line {number}"));
        var editor = new PayloadEditor { Payload = payload, Height = 300 };
        var label = new TextBlock { Text = "Token label" };
        var root = new StackPanel { Children = { label, header, editor } };
        var window = new Window { Content = root, Width = 800, Height = 600 };
        window.Show();
        try
        {
            // The term is set once at the top, as the inspector does, and reaches every control below it.
            SearchHighlight.SetTerm(root, "token");
            window.UpdateLayout();

            var runs = header.Inlines!.OfType<Run>().ToList();
            await Assert.That(string.Concat(runs.Select(run => run.Text))).IsEqualTo("Bearer TOKEN-1 and token-2");
            var marked = string.Join(",", runs.Where(run => run.Background is not null).Select(run => run.Text));
            await Assert.That(marked).IsEqualTo("TOKEN,token");

            // Text blocks that don't show their text for marking keep it.
            await Assert.That(label.Text).IsEqualTo("Token label");
            await Assert.That(label.Inlines is null || label.Inlines.Count == 0).IsTrue();

            // The body scrolls down to its first match.
            await Assert.That(editor.FirstMatchLine).IsEqualTo(700);
            var shown = editor.TextArea.TextView.VisualLines;
            await Assert.That(shown.Any(line => line.FirstDocumentLine.LineNumber == 700)).IsTrue();

            // Clearing the filter shows plain text again.
            SearchHighlight.SetTerm(root, null);
            window.UpdateLayout();
            await Assert.That(header.Inlines is null || header.Inlines.Count == 0).IsTrue();
            await Assert.That(header.Text).IsEqualTo("Bearer TOKEN-1 and token-2");
            await Assert.That(editor.FirstMatchLine).IsEqualTo(0);
            await Assert.That(label.Text).IsEqualTo("Token label");
        }
        finally
        {
            window.Close();
        }

        return true;
    }

    private static async Task<bool> VerifyAsync()
    {
        var payload = "var a=1;\n" + string.Concat(Enumerable.Range(0, 10_000).Select(number => $"f({number});")) + "\nend";
        var editor = new PayloadEditor { Payload = payload };
        var window = new Window { Content = editor, Width = 800, Height = 600 };
        window.Show();
        try
        {
            // The long line is shown in pieces, and copying gives it back whole.
            await Assert.That(editor.Document.LineCount).IsGreaterThan(3);
            editor.TextArea.Focus();
            editor.SelectAll();
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            await Assert.That(await window.Clipboard!.TryGetTextAsync()).IsEqualTo(payload);
            await Assert.That(editor.SelectedOriginalText).IsEqualTo(payload);
        }
        finally
        {
            window.Close();
        }

        return true;
    }
}
