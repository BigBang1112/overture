using System.Globalization;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Styling;
using Overture.Contracts;
using Overture.Desktop;
using Overture.Desktop.Logging;

namespace Overture.Demo;

/// <summary>
/// Records the README's demo GIFs, in the light and the dark theme, and renders the repository's social preview.
/// The real desktop, proxy, and rules worker run off screen while curl sends a game backend's traffic through the
/// proxy. Needs curl and ffmpeg on the PATH, and ports 8866 and 3000 free, so quit Overture first.
/// </summary>
/// <example>dotnet run --project tools/Overture.Demo -- docs</example>
internal static class Program
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    public static async Task<int> Main(string[] args)
    {
        // The GIFs are in English, whatever the language of the machine that records them.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentCulture =
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

        var output = Path.GetFullPath(args.Length > 0 ? args[0] : "docs");
        Directory.CreateDirectory(output);
        var work = Directory.CreateTempSubdirectory("overture-demo-");
        Environment.SetEnvironmentVariable(LogDirectory.OverrideVariable, Path.Combine(work.FullName, "logs"));

        await using var backend = await GameBackend.StartAsync();
        foreach (var (theme, name) in new[] { (ThemeVariant.Light, "demo-light.gif"), (ThemeVariant.Dark, "demo-dark.gif") })
        {
            var frames = Directory.CreateDirectory(Path.Combine(work.FullName, $"frames-{theme}"));
            var data = new DataFolder(Path.Combine(work.FullName, $"data-{theme}"));
            Walkthrough.PrepareData(data);

            var session = HeadlessUnitTestSession.StartNew(typeof(Program));
            IReadOnlyList<Frame> recorded;
            try
            {
                recorded = await session.Dispatch(
                    async () =>
                    {
                        var walkthrough = await Walkthrough.RecordAsync(data, theme, frames.FullName);
                        if (theme == ThemeVariant.Dark)
                        {
                            SocialPreview.Render(
                                Path.Combine(frames.FullName, Walkthrough.StillName), Path.Combine(output, SocialPreview.FileName));
                        }

                        return walkthrough;
                    },
                    CancellationToken.None);
            }
            finally
            {
                await Task.Run(session.Dispose);
            }

            var gif = Path.Combine(output, name);
            await Gif.EncodeAsync(recorded, gif);
            Console.WriteLine($"{gif}: {recorded.Count} frames, {recorded.Sum(frame => frame.Milliseconds) / 1000.0:0.0} s");
        }

        try
        {
            work.Delete(recursive: true);
        }
        catch (IOException)
        {
            // The desktop's log file stays open until the process exits; the temporary folder is left behind.
        }

        return 0;
    }
}
