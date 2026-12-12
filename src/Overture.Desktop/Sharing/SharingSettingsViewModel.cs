using System.ComponentModel;
using System.Runtime.CompilerServices;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Sharing;

/// <summary>The names the user adds to the built-in list of secret names that redaction replaces.</summary>
internal sealed class SharingSettingsViewModel : INotifyPropertyChanged
{
    private readonly SettingsStore _store;

    public SharingSettingsViewModel(SettingsStore store)
    {
        _store = store;
        RedactedNamesText = string.Join('\n', store.Current.RedactedNames);
        SaveCommand = new UiCommand(Save);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Extra header, query, form, or JSON field names, one per line.</summary>
    public string RedactedNamesText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    } = string.Empty;

    public string? Message
    {
        get;
        private set => SetField(ref field, value);
    }

    public UiCommand SaveCommand { get; }

    /// <summary>The redactor with the built-in names and the saved extra names.</summary>
    public Redactor CreateRedactor()
    {
        return new Redactor(new SecretNames(_store.Current.RedactedNames));
    }

    public void Save()
    {
        var names = ParseNames(RedactedNamesText);
        _store.Update(settings => settings with { RedactedNames = names });
        RedactedNamesText = string.Join('\n', names);
        Message = names.Count == 0 ? "Only the built-in names are redacted." : "Names saved.";
    }

    public static IReadOnlyList<string> ParseNames(string text)
    {
        return text.Split(['\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(name => SecretNames.Normalize(name).Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
