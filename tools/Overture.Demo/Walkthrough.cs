using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Overture.Contracts;
using Overture.Desktop.Views;

namespace Overture.Demo;

/// <summary>What the demo shows: traffic arriving, the inspector, a rule's answer, the filter, and the rules script.</summary>
internal static class Walkthrough
{
    /// <summary>The inspector showing JSON bodies, without the pointer, saved beside the frames.</summary>
    public const string StillName = "still.png";

    private const int ProxyPort = Contracts.ProxyPort.Default;

    /// <summary>The requests curl sends, and how long the GIF shows each one arriving.</summary>
    private static readonly (string[] Arguments, int Hold)[] Requests =
    [
        (["--header", "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiI4MTQyIn0.k3v", Url("/api/players/me")], 420),
        (["--header", "Accept: application/json", Url("/api/leaderboard?season=4&limit=10")], 360),
        ([Url("/assets/avatar.png")], 360),
        (["--header", "Accept: application/json", Url("/api/inventory")], 360),
        (["--header", "Content-Type: application/json", "--data", """{"mode":"ranked","region":"eu-west","party":[8142]}""",
            Url("/api/matchmaking/join")], 360),
        ([Url("/api/quests/daily")], 360),
        ([Url("/api/matches/1009")], 360),
        ([Url("/api/news?lang=en")], 360),
        (["--header", "Content-Type: application/json", "--data", """{"matchId":1010,"result":"win","score":2450}""",
            Url("/api/matches/1010/result")], 900),
    ];

    /// <summary>Writes settings and a rules script that answers for the quests service.</summary>
    public static void PrepareData(DataFolder data)
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllText(data.Settings, JsonSerializer.Serialize(new
        {
            proxyPort = ProxyPort,
            rulesEnabled = true,
            inspectionSetupDismissed = true,
            checkForUpdates = false
        }));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "rules.csx"), data.RulesScript);
    }

    public static async Task<IReadOnlyList<Frame>> RecordAsync(DataFolder data, ThemeVariant theme, string folder)
    {
        Application.Current!.RequestedThemeVariant = theme;
        var window = new MainWindow(data, new NoCertificateTrust());

        // Subpixel text suits the pixels of an LCD, not a picture shown at any size; it fringes letters with color.
        TextOptions.SetTextRenderingMode(window, TextRenderingMode.Antialias);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();

        var recording = new Recording(window, folder);
        var captures = window.Model.Captures;
        await recording.UntilAsync(
            () => window.Model.Proxy.ProxyAddress is not null &&
                window.Model.Rules.StatusText.StartsWith("Running", StringComparison.Ordinal),
            "the proxy and the rules worker");

        // Listening, with nothing captured yet; then the traffic arrives.
        recording.Shot(1000);
        for (var index = 0; index < Requests.Length; index++)
        {
            await Curl.SendAsync(ProxyPort, Requests[index].Arguments);
            var count = index + 1;
            await recording.UntilAsync(
                () => captures.Requests.Count >= count &&
                    captures.Requests[count - 1].StatusText is [>= '0' and <= '9', ..],
                $"request {count}");
            recording.Shot(Requests[index].Hold);
        }

        // The matchmaking request's overview, header fields, and JSON bodies.
        await recording.ClickAsync(Row(window, "/api/matchmaking/join"), hold: 1200);
        await recording.ClickAsync(Find<TabItem>(window, "InspectorHeadersTab"), hold: 1500);
        await recording.ClickAsync(Find<TabItem>(window, "InspectorBodyTab"), hold: 1600);
        recording.Still(Path.Combine(folder, StillName));

        // An image body, then the response the rule answered with.
        await recording.ClickAsync(Row(window, "/assets/avatar.png"), hold: 1200);
        await recording.ClickAsync(Row(window, "/api/quests/daily"), hold: 1000);
        await recording.ClickAsync(Find<TabItem>(window, "InspectorRulesTab"), hold: 1600);

        // Filtering the list.
        await recording.ClickAsync(Find<TextBox>(window, "FilterBox"), hold: 250, shiftLeft: 0.3);
        await recording.TypeAsync("matches");
        await Task.Delay(300);
        recording.Shot(900);
        await recording.ClickAsync(Row(window, "/api/matches/1009"), hold: 1300);

        // The rules script behind the answer.
        await recording.ClickAsync(Find<TabItem>(window, "RulesTab"), hold: 2200);

        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return recording.Frames;
    }

    private static string Url(string pathAndQuery)
    {
        return new Uri(GameBackend.Address, pathAndQuery).AbsoluteUri;
    }

    private static Control Row(MainWindow window, string path)
    {
        var request = window.Model.Captures.Requests.First(request => request.Url.Contains(path, StringComparison.Ordinal));
        return Find<ListBox>(window, "RequestList").ContainerFromItem(request) ??
            throw new InvalidOperationException($"The row for {path} is not in the list.");
    }

    private static T Find<T>(Window window, string name)
        where T : Control
    {
        return window.GetLogicalDescendants().OfType<T>().FirstOrDefault(control => control.Name == name) ??
            throw new InvalidOperationException($"{name} was not found.");
    }
}
