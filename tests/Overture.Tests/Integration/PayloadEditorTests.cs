using Avalonia.Controls;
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
