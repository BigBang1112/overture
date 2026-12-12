using System.Globalization;
using System.Text;

namespace Overture.Desktop.Sharing;

/// <summary>What a redaction replaced, by place, so the reader can check it before sharing.</summary>
internal sealed class RedactionReport
{
    private readonly List<(string Place, List<(string Name, int Count)> Names)> _places = [];

    public bool IsEmpty => _places.Count == 0;

    /// <summary>Records one replaced value, such as the Authorization header in the request headers.</summary>
    public void Add(string place, string name)
    {
        var names = _places.Find(entry => entry.Place == place).Names;
        if (names is null)
        {
            names = [];
            _places.Add((place, names));
        }

        var index = names.FindIndex(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            names.Add((name, 1));
        }
        else
        {
            names[index] = (names[index].Name, names[index].Count + 1);
        }
    }

    /// <summary>The names redacted in one place, for tests and previews.</summary>
    public IReadOnlyList<string> NamesIn(string place)
    {
        return _places.Find(entry => entry.Place == place).Names?.Select(entry => entry.Name).ToArray() ?? [];
    }

    /// <summary>One line per place, such as <c>Request headers: Authorization, Cookie (2 values)</c>.</summary>
    public IReadOnlyList<string> Lines()
    {
        return _places.Select(entry => new StringBuilder(entry.Place).Append(": ").AppendJoin(", ", entry.Names.Select(
                name => name.Count == 1
                    ? name.Name
                    : string.Create(CultureInfo.InvariantCulture, $"{name.Name} ({name.Count} values)")))
            .ToString())
            .ToArray();
    }

    /// <summary>The <see cref="Lines"/> as one text, or a sentence saying nothing was redacted.</summary>
    public string Describe()
    {
        return IsEmpty ? "Nothing matched a known secret name or format." : string.Join('\n', Lines());
    }
}
