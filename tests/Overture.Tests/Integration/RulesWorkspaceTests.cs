using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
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

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(20, cancellationToken);
        }
    }

    private static async Task<bool> VerifyAsync(LoopbackOrigin origin, CancellationToken cancellationToken)
    {
        var window = new MainWindow(new FakeCertificateTrust());
        var captures = (Desktop.Capture.CaptureViewModel)window.DataContext!;
        var rules = window.Rules;
        window.Show();
        try
        {
            await WaitUntilAsync(() => captures.ProxyAddress is not null, cancellationToken);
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

            using (var handler = new SocketsHttpHandler { Proxy = new WebProxy(new Uri(captures.ProxyAddress!), BypassOnLocal: false) })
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
            await WaitUntilAsync(() => captures.Sessions.Any(item => item.Capture.RequestRule is not null), cancellationToken);
            DesktopTests.Find<ListBox>(window, "SessionList").SelectedItem =
                captures.Sessions.First(item => item.Capture.RequestRule is not null);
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

            editor.Text = "void OnRequest(Request request) { request.Nope(); }";
            await rules.AnalyzeNowAsync();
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

        return true;
    }
}
