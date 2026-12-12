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
    public string Describe()
    {
        if (IsEmpty)
        {
            return "Nothing matched a known secret name or format.";
        }

        var text = new StringBuilder();
        foreach (var (place, names) in _places)
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(place).Append(": ").AppendJoin(", ", names.Select(entry => entry.Count == 1
                ? entry.Name
                : string.Create(CultureInfo.CurrentCulture, $"{entry.Name} ({entry.Count} values)")));
        }

        return text.ToString();
    }
}
