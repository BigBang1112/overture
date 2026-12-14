using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class WrapAnywhereTests
{
    private const string Title =
        "GET https://example.test/ingame/servers/online?environments%5b%5d=Stadium&excludeLobby=0&offset=0&length=10&order=DESC";

    [Test]
    public async Task ALongUrlFillsEachLineAndCopiesWhole(CancellationToken cancellationToken)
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
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Width = 300 };
        WrapAnywhere.SetText(block, Title);
        var window = new Window { Content = block, Width = 400, Height = 300 };
        window.Show();
        try
        {
            window.UpdateLayout();

            // Without the added breaks, the first line would end after "/ingame/" or "/servers/".
            var lines = block.TextLayout.TextLines;
            await Assert.That(lines.Count).IsGreaterThan(1);
            await Assert.That(lines[0].Width).IsGreaterThan(290);

            block.Focus();
            block.SelectAll();
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            await Assert.That(await window.Clipboard!.TryGetTextAsync()).IsEqualTo(Title);
        }
        finally
        {
            window.Close();
        }

        return true;
    }
}
