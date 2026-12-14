using System.Reflection;
using System.Runtime.InteropServices;

namespace Overture.Desktop.About;

/// <summary>What the About tab shows: this copy's version, the project's links, and the licenses.</summary>
internal sealed class AboutViewModel
{
    private static readonly Uri Repository = new("https://github.com/BigBang1112/overture/");

    public AboutViewModel()
        : this(
            typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            Environment.Version.ToString(),
            $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}")
    {
    }

    /// <param name="informationalVersion">The build's version, with the commit after a plus sign.</param>
    public AboutViewModel(string? informationalVersion, string runtimeVersion, string system)
    {
        Version = FormatVersion(informationalVersion);
        Details = $"Overture {Version} · .NET {runtimeVersion} · {system}";
    }

    /// <summary>The version, with the first 7 characters of its commit, as in 0.1.0 (1a2b3c4).</summary>
    public string Version { get; }

    /// <summary>The version, the runtime, and the system, on one line that can be selected for a bug report.</summary>
    public string Details { get; }

    public Uri SourceUri => Repository;

    public Uri IssuesUri { get; } = new(Repository, "issues");

    public Uri ReleasesUri { get; } = new(Repository, "releases");

    public Uri LicenseUri { get; } = new(Repository, "blob/main/LICENSE");

    public Uri KoFiUri { get; } = new("https://ko-fi.com/bigbang1112");

    public Uri PayPalUri { get; } = new("https://paypal.me/bigbang1112");

    /// <summary>What the published app bundles, from its packages and fonts.</summary>
    public IReadOnlyList<ThirdPartyComponent> ThirdParty { get; } =
    [
        new(".NET and Roslyn", "MIT", new("https://github.com/dotnet")),
        new("Avalonia", "MIT", new("https://github.com/AvaloniaUI/Avalonia")),
        new("AvaloniaEdit", "MIT", new("https://github.com/AvaloniaUI/AvaloniaEdit")),
        new("AvaloniaHex", "MIT", new("https://github.com/Washi1337/AvaloniaHex")),
        new("TextMateSharp", "MIT", new("https://github.com/danipen/TextMateSharp")),
        new("Onigwrap", "MIT", new("https://github.com/aikawayataro/Onigwrap")),
        new("Oniguruma", "BSD-2-Clause", new("https://github.com/kkos/oniguruma")),
        new("SkiaSharp and HarfBuzzSharp", "MIT", new("https://github.com/mono/SkiaSharp")),
        new("Skia", "BSD-3-Clause", new("https://skia.org/")),
        new("HarfBuzz", "MIT", new("https://github.com/harfbuzz/harfbuzz")),
        new("ANGLE", "BSD-3-Clause", new("https://chromium.googlesource.com/angle/angle")),
        new("Tmds.DBus", "MIT", new("https://github.com/tmds/Tmds.DBus")),
        new("MicroCom", "MIT", new("https://github.com/kekekeks/MicroCom")),
        new("Velopack", "MIT", new("https://github.com/velopack/velopack")),
        new("MCP C# SDK", "Apache-2.0", new("https://github.com/modelcontextprotocol/csharp-sdk")),
        new("Rubik", "OFL-1.1", new("https://github.com/googlefonts/rubik")),
        new("JetBrains Mono", "OFL-1.1", new("https://github.com/JetBrains/JetBrainsMono")),
        new("Chivo Mono", "OFL-1.1", new("https://github.com/Omnibus-Type/Chivo"))
    ];

    internal static string FormatVersion(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return "unknown";
        }

        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0)
        {
            return informationalVersion;
        }

        var commit = informationalVersion[(plus + 1)..];
        var version = informationalVersion[..plus];
        return commit.Length == 0 ? version : $"{version} ({commit[..Math.Min(7, commit.Length)]})";
    }
}
