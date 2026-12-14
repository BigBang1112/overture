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
        await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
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
            await WaitUntilAsync(() => model.Proxy.ProxyAddress is not null, cancellationToken);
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
