using System.Collections;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;

namespace Overture.Scripting.Api;

/// <summary>
/// The header fields of the message a rule is handling. Names compare case-insensitively. Changes take effect after the
/// rule returns, and only if Overture accepts all of them; otherwise the original message is forwarded.
/// </summary>
public sealed class Headers : IEnumerable<KeyValuePair<string, string>>
{
    private readonly List<KeyValuePair<string, string>> _fields;
    private readonly List<HeaderEdit> _edits = [];

    internal Headers(IEnumerable<CapturedHeader> fields)
    {
        _fields = fields.Select(field => KeyValuePair.Create(field.Name, field.Value)).ToList();
    }

    /// <summary>The values of every field with the name, joined by commas, or <see langword="null"/> if there are none.</summary>
    /// <remarks>Setting a value replaces every field with the name; setting <see langword="null"/> removes them.</remarks>
    public string? this[string name]
    {
        get
        {
            var values = GetValues(name).ToArray();
            return values.Length == 0 ? null : string.Join(", ", values);
        }

        set
        {
            if (value is null)
            {
                Remove(name);
            }
            else
            {
                Set(name, value);
            }
        }
    }

    internal IReadOnlyList<HeaderEdit> Edits => _edits;

    public IEnumerable<string> GetValues(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _fields.Where(field => Matches(field, name)).Select(field => field.Value).ToArray();
    }

    public bool Contains(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _fields.Exists(field => Matches(field, name));
    }

    /// <summary>Replaces every field with the name by one field, where the first one was, or adds it at the end.</summary>
    public void Set(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        var index = _fields.FindIndex(field => Matches(field, name));
        _fields.RemoveAll(field => Matches(field, name));
        _fields.Insert(index < 0 ? _fields.Count : index, KeyValuePair.Create(name, value));
        _edits.Add(new HeaderEdit(HeaderEditKind.Set, name, value));
    }

    /// <summary>Adds a field after the existing ones, keeping any fields with the same name.</summary>
    public void Add(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        _fields.Add(KeyValuePair.Create(name, value));
        _edits.Add(new HeaderEdit(HeaderEditKind.Add, name, value));
    }

    /// <summary>Removes every field with the name.</summary>
    /// <returns>Whether there was any.</returns>
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_fields.RemoveAll(field => Matches(field, name)) == 0)
        {
            return false;
        }

        _edits.Add(new HeaderEdit(HeaderEditKind.Remove, name, null));
        return true;
    }

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
    {
        return _fields.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    private static bool Matches(KeyValuePair<string, string> field, string name)
    {
        return string.Equals(field.Key, name, StringComparison.OrdinalIgnoreCase);
    }
}
