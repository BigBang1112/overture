using System.Globalization;

namespace Overture.Cli;

/// <summary>A command's options, as in <c>--host api.example.com --json</c>, and its other arguments.</summary>
internal sealed class CommandArguments
{
    private readonly Dictionary<string, string> _options;

    private CommandArguments(Dictionary<string, string> options, List<string> positional, bool json)
    {
        _options = options;
        Positional = positional;
        Json = json;
    }

    public IReadOnlyList<string> Positional { get; }

    /// <summary>Whether <c>--json</c> asks for JSON instead of text.</summary>
    public bool Json { get; }

    /// <summary>Reads the arguments, allowing only the named options; null with the problem when they're wrong.</summary>
    public static CommandArguments? Parse(IReadOnlyList<string> args, IReadOnlyCollection<string> options, out string? problem)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var positional = new List<string>();
        var json = false;
        for (var i = 0; i < args.Count; i++)
        {
            var argument = args[i];
            if (argument == "--json")
            {
                json = true;
            }
            else if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(argument);
            }
            else if (!options.Contains(argument[2..]))
            {
                problem = $"Unknown option {argument}.";
                return null;
            }
            else if (i + 1 == args.Count)
            {
                problem = $"{argument} needs a value.";
                return null;
            }
            else
            {
                values[argument[2..]] = args[++i];
            }
        }

        problem = null;
        return new CommandArguments(values, positional, json);
    }

    public string? Text(string name)
    {
        return _options.GetValueOrDefault(name);
    }

    /// <summary>The option as a whole number in range, null when it's absent; false with the problem when it's wrong.</summary>
    public bool TryNumber(string name, long minimum, long maximum, out long? value, out string? problem)
    {
        value = null;
        problem = null;
        if (!_options.TryGetValue(name, out var text))
        {
            return true;
        }

        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
            number >= minimum && number <= maximum)
        {
            value = number;
            return true;
        }

        problem = maximum == long.MaxValue
            ? $"--{name} must be a whole number of at least {minimum}."
            : $"--{name} must be a whole number from {minimum} to {maximum}.";
        return false;
    }
}
