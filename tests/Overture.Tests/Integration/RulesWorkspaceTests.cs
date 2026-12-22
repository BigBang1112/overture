using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia;
using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using Overture.Desktop.Rules;
using Overture.Desktop.Views;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class RulesWorkspaceTests
{
    private const string Script = """
        void OnRequest(Request request)
        {
            request.Headers["X-Name"] = "edited in the desktop";
        }
        """;

    [Test]
    public async Task ScriptSavedInTheEditorRunsInTheProxy(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var origin = await LoopbackOrigin.StartAsync(timeout.Token);
        DesktopTests.UseFreshSettings();

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyAsync(origin, timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task ClosingWithUnsavedEditsAsksWhetherToSaveThem(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        DesktopTests.UseFreshSettings();

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        try
        {
            await session.Dispatch(() => VerifyCloseAsync(timeout.Token), timeout.Token);
        }
        finally
        {
            await Task.Run(session.Dispose, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyCloseAsync(CancellationToken cancellationToken)
    {
        // The command key saves: Ctrl here, Cmd on macOS.
        var (window, rules, closed) = await OpenRulesAsync(cancellationToken);
        var editor = DesktopTests.Find<TextEditor>(window, "ScriptEditor");
        editor.Text = "// first edit";
        await Assert.That(DesktopTests.Find<Button>(window, "SaveRulesButton").HotKey)
            .IsEqualTo(new KeyGesture(Key.S, KeyModifiers.Control));
        editor.TextArea.Focus();
        window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
        await Assert.That(rules.IsDirty).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(rules.FilePath, cancellationToken)).IsEqualTo("// first edit");

        // Cancel keeps the window and the edits; Don't save closes without writing them.
        editor.Text = "// second edit";
        await AnswerCloseAsync(window, "CancelCloseButton", cancellationToken);
        await Assert.That(window.IsVisible).IsTrue();
        await Assert.That(rules.EditedText).IsEqualTo("// second edit");
        await AnswerCloseAsync(window, "DiscardAndCloseButton", cancellationToken);
        await closed.WaitAsync(cancellationToken);
        await Assert.That(await File.ReadAllTextAsync(rules.FilePath, cancellationToken)).IsEqualTo("// first edit");

        // Save writes the edits, then closes.
        (window, rules, closed) = await OpenRulesAsync(cancellationToken);
        DesktopTests.Find<TextEditor>(window, "ScriptEditor").Text = "// third edit";
        await AnswerCloseAsync(window, "SaveAndCloseButton", cancellationToken);
        await closed.WaitAsync(cancellationToken);
        await Assert.That(await File.ReadAllTextAsync(rules.FilePath, cancellationToken)).IsEqualTo("// third edit");
        return true;
    }

    private static async Task<(MainWindow Window, RulesViewModel Rules, Task Closed)> OpenRulesAsync(
        CancellationToken cancellationToken)
    {
        var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        var model = window.Model;
        var captures = model.Captures;
        window.Show();
        await DesktopTests.WaitUntilListeningAsync(window, cancellationToken);
        DesktopTests.Find<TabControl>(window, "WorkspaceTabs").SelectedItem = DesktopTests.Find<TabItem>(window, "RulesTab");
        window.UpdateLayout();
        return (window, window.Model.Rules, closed.Task);
    }

    private static async Task AnswerCloseAsync(Window window, string button, CancellationToken cancellationToken)
    {
        window.Close();
        await WaitUntilAsync(() => window.OwnedWindows.OfType<UnsavedRulesDialog>().Any(), cancellationToken);
        var dialog = window.OwnedWindows.OfType<UnsavedRulesDialog>().Single();
        DesktopTests.Click(dialog, button);
        await WaitUntilAsync(() => !window.OwnedWindows.Contains(dialog), cancellationToken);

        // Lets the window act on the answer before the test goes on.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, cancellationToken);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(20, cancellationToken);
        }
    }

    private static async Task<bool> VerifyAsync(LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var window = new MainWindow(DesktopTests.Data, new FakeCertificateTrust());
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        var model = window.Model;
        var captures = model.Captures;
        var rules = window.Model.Rules;
        window.Show();
        try
        {
            await DesktopTests.WaitUntilListeningAsync(window, cancellationToken);
            await Assert.That(rules.StatusText).StartsWith("Off");

            var workspace = DesktopTests.Find<TabControl>(window, "WorkspaceTabs");
            workspace.SelectedItem = DesktopTests.Find<TabItem>(window, "RulesTab");
            window.UpdateLayout();
            var editor = DesktopTests.Find<TextEditor>(window, "ScriptEditor");
            await Assert.That(editor.Text).Contains("void OnResponse(Response response)");

            editor.Text = Script;
            await Assert.That(rules.Title).IsEqualTo("rules.csx (not saved)");
            DesktopTests.Find<CheckBox>(window, "RunRulesBox").IsChecked = true;
            DesktopTests.Click(window, "SaveRulesButton");
            await WaitUntilAsync(() => rules.StatusText.StartsWith("Running version", StringComparison.Ordinal), cancellationToken);
            await Assert.That(rules.IsDirty).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(rules.FilePath, cancellationToken)).IsEqualTo(Script);

            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(model.Proxy.ProxyAddress!), BypassOnLocal: false) })
            using (var client = new HttpClient(handler, disposeHandler: false))
            {
                // The saved template may load first; wait until the edited script is the one running.
                await WaitUntilAsync(() => rules.StatusText == "Running version 2", cancellationToken);
                using var request = new HttpRequestMessage(HttpMethod.Get, origin.Http("/header"));
                request.Headers.Add(LoopbackOrigin.EchoedHeader, "original");
                using var response = await client.SendAsync(request, cancellationToken);
                await Assert.That(await response.Content.ReadAsStringAsync(cancellationToken)).IsEqualTo("edited in the desktop");
            }

            // The capture's inspector says what the rule changed.
            workspace.SelectedItem = DesktopTests.Find<TabItem>(window, "CaptureTab");
            window.UpdateLayout();
            await WaitUntilAsync(() => captures.Requests.Any(item => item.Capture.RequestRule is not null), cancellationToken);
            DesktopTests.Find<ListBox>(window, "RequestList").SelectedItem =
                captures.Requests.First(item => item.Capture.RequestRule is not null);
            var inspectorTabs = DesktopTests.Find<TabControl>(window, "Inspector");
            inspectorTabs.SelectedItem = DesktopTests.Find<TabItem>(inspectorTabs, "InspectorRulesTab");
            window.UpdateLayout();
            var trace = captures.Inspector!.RuleTraces.Single();
            await Assert.That(trace.Summary).IsEqualTo("OnRequest · version 2 · applied 1 change");
            await Assert.That(trace.Changes).IsEquivalentTo(new[] { "Set X-Name: edited in the desktop" });
            await Assert.That(DesktopTests.Find<ItemsControl>(inspectorTabs, "RuleTraces").IsEffectivelyVisible).IsTrue();
            await Assert.That(captures.Inspector.Fields).Contains(new Desktop.Inspector.InspectorField("Rules", "OnRequest applied 1 change"));
            workspace.SelectedItem = DesktopTests.Find<TabItem>(window, "RulesTab");
            window.UpdateLayout();

            // Typing a dot offers the members of what is before it; Enter inserts the highlighted one.
            editor.Text = "void OnRequest(Request request) { request }";
            editor.CaretOffset = editor.Text.IndexOf(" }", StringComparison.Ordinal);
            editor.TextArea.Focus();
            window.KeyTextInput(".");
            var view = DesktopTests.Find<RulesWorkspaceView>(window, "RulesWorkspace");
            await WaitUntilAsync(() => view.Completion is not null, cancellationToken);
            var offered = view.Completion!.CompletionList.CompletionData.Select(item => item.Text).ToArray();
            await Assert.That(offered).Contains("Headers").And.Contains("BodyText");
            view.Completion.CompletionList.SelectItem("Head");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Assert.That(editor.Text).IsEqualTo("void OnRequest(Request request) { request.Headers }");

            // The arrows move through the whole list, and Enter inserts the row they reached.
            const string beforeDot = "void OnRequest(Request request) { request| }";
            await CompleteAsync(beforeDot, ".", "", accept: false);
            var rows = view.Completion!.CompletionList.CompletionData.Select(item => item.Text).ToArray();
            for (var row = 0; row < 4; row++)
            {
                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                await Assert.That(view.Completion.CompletionList.SelectedItem?.Text).IsEqualTo(rows[row]);
            }

            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Assert.That(editor.Text).IsEqualTo(beforeDot.Replace("|", "." + rows[2], StringComparison.Ordinal));

            // A click inserts the row under the pointer, also after typing has narrowed the list.
            foreach (var typed in new[] { "", "H" })
            {
                await CompleteAsync(beforeDot, ".", typed, accept: false);
                await WaitUntilAsync(() => ListTop() is var top && top >= CaretLineTop() && top < CaretLineTop() + 60, cancellationToken);
                var clicked = view.Completion!.CompletionList.ListBox.GetVisualDescendants().OfType<ListBoxItem>().ElementAt(2);
                var name = ((AvaloniaEdit.CodeCompletion.ICompletionData)clicked.DataContext!).Text;
                var point = clicked.TranslatePoint(new Point(40, clicked.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                await Assert.That(editor.Text).IsEqualTo(beforeDot.Replace("|", "." + name, StringComparison.Ordinal));
                await Assert.That(view.Completion).IsNull();
            }

            // A quote offers header names, whose hyphens keep the list open; a name it doesn't know stays as typed.
            await CompleteAsync("void OnRequest(Request request) { request.Headers[| }", "\"", "Content-T", accept: true);
            await Assert.That(editor.Text).IsEqualTo("void OnRequest(Request request) { request.Headers[\"Content-Type }");
            await CompleteAsync("void OnRequest(Request request) { request.Headers[| }", "\"", "Content", accept: false);
            window.KeyTextInput("\"");
            await Assert.That(editor.Text).IsEqualTo("void OnRequest(Request request) { request.Headers[\"Content\" }");
            await Assert.That(view.Completion).IsNull();

            // A hook comes whole, with the caret in its body.
            await CompleteAsync("|", "O", "nReq", accept: true);
            await Assert.That(editor.Text.ReplaceLineEndings("\n")).IsEqualTo("void OnRequest(Request request)\n{\n    \n}");
            await Assert.That(editor.TextArea.Caret.Line).IsEqualTo(3);
            await Assert.That(editor.TextArea.Caret.Column).IsEqualTo(5);

            // The parameters of a call show while it is written, with the current one emphasized.
            editor.Text = "void OnRequest(Request request) { request.Respond }";
            editor.CaretOffset = editor.Text.IndexOf(" }", StringComparison.Ordinal);
            window.KeyTextInput("(");
            await WaitUntilAsync(() => view.Signatures.IsOpen, cancellationToken);
            await Assert.That(view.Signatures.Text).StartsWith("void Request.Respond(int statusCode, ");
            await Assert.That(view.Signatures.CurrentParameter).IsEqualTo("int statusCode");
            await WaitUntilAsync(() => DistanceAboveCaretLine() is >= 0 and <= 6, cancellationToken);
            foreach (var character in "200, null,")
            {
                window.KeyTextInput(character.ToString());
            }

            await WaitUntilAsync(() => view.Signatures.CurrentParameter?.Contains("body", StringComparison.Ordinal) == true, cancellationToken);
            var overload = view.Signatures.Text;
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            await Assert.That(view.Signatures.Text).IsNotEqualTo(overload);
            foreach (var character in " null)")
            {
                view.Completion?.Close();
                window.KeyTextInput(character.ToString());
            }

            await WaitUntilAsync(() => !view.Signatures.IsOpen, cancellationToken);

            // The description beside the list belongs to the app, so it follows its theme.
            await CompleteAsync("void OnRequest(Request request) { request| }", ".", "", accept: false);
            await Assert.That(view.Completion!.GetLogicalChildren().OfType<Avalonia.Controls.Primitives.Popup>().Count()).IsEqualTo(1);
            view.Completion.Close();

            // How far the parameters' lower edge is above the line being written.
            double DistanceAboveCaretLine()
            {
                window.UpdateLayout();
                var popup = view.Signatures.Child!;
                var bottom = popup.TranslatePoint(new Point(0, popup.Bounds.Height), window)!.Value.Y;
                return CaretLineTop() - bottom;
            }

            // A popup opens in the window's corner and moves to its place with the next layout.
            double ListTop()
            {
                window.UpdateLayout();
                return view.Completion!.CompletionList.TranslatePoint(default, window)!.Value.Y;
            }

            double CaretLineTop()
            {
                var textView = editor.TextArea.TextView;
                var line = textView.GetVisualPosition(editor.TextArea.Caret.Position, AvaloniaEdit.Rendering.VisualYPosition.LineTop) - textView.ScrollOffset;
                return textView.TranslatePoint(line, window)!.Value.Y;
            }

            async Task CompleteAsync(string text, string opening, string rest, bool accept)
            {
                editor.Text = text.Replace("|", "", StringComparison.Ordinal);
                editor.CaretOffset = text.IndexOf('|', StringComparison.Ordinal);
                editor.TextArea.Focus();
                window.KeyTextInput(opening);
                await WaitUntilAsync(() => view.Completion is not null, cancellationToken);
                foreach (var character in rest)
                {
                    window.KeyTextInput(character.ToString());
                }

                await Assert.That(view.Completion).IsNotNull();
                if (accept)
                {
                    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                }
            }

            // The Rules tab is showing, so the script is checked in the background after a typing pause.
            editor.Text = "void OnRequest(Request request) { request.Nope(); }";
            await WaitUntilAsync(() => rules.Problems.Any(problem => problem.Message.Contains("Nope", StringComparison.Ordinal)), cancellationToken);
            var problems = DesktopTests.Find<ListBox>(window, "ProblemList");
            window.UpdateLayout();
            await Assert.That(problems.IsEffectivelyVisible).IsTrue();
            await Assert.That(problems.ItemCount).IsEqualTo(1);
            problems.SelectedIndex = 0;
            await Assert.That(editor.SelectedText).IsEqualTo("Nope");

            DesktopTests.Click(window, "SaveRulesButton");
            await WaitUntilAsync(() => rules.HasStatusError, cancellationToken);
            await Assert.That(rules.StatusText).Contains("Version 2 is still running");

            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                window.UpdateLayout();
                await Assert.That(editor.IsEffectivelyVisible).IsTrue();
            }
        }
        finally
        {
            window.Close();
        }

        // The window closes once the proxy has stopped; until then its agent endpoint still listens.
        await closed.Task.WaitAsync(cancellationToken);
        return true;
    }
}
