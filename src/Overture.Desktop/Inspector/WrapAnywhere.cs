using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Microsoft.Extensions.Logging.Abstractions;

namespace Overture.Desktop.Inspector;

/// <summary>
/// Lets a text block wrap its text at any character, so a URL fills each line instead of breaking only after a slash
/// or question mark. The text is shown with a zero-width space between characters, and copied without them.
/// </summary>
internal static class WrapAnywhere
{
    private const char BreakOpportunity = '​';

    /// <summary>The text a text block shows, wrapping at any character.</summary>
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<SelectableTextBlock, string?>("Text", typeof(WrapAnywhere));

    static WrapAnywhere()
    {
        TextProperty.Changed.AddClassHandler<SelectableTextBlock>(Show);
    }

    public static string? GetText(SelectableTextBlock block)
    {
        return block.GetValue(TextProperty);
    }

    public static void SetText(SelectableTextBlock block, string? value)
    {
        block.SetValue(TextProperty, value);
    }

    /// <summary>Adds a break opportunity between characters, except next to whitespace, which already has one.</summary>
    public static string AddBreaks(string text)
    {
        var result = new StringBuilder(text.Length * 2);
        for (var index = 0; index < text.Length; index++)
        {
            result.Append(text[index]);
            if (index + 1 < text.Length && !char.IsWhiteSpace(text[index]) && !char.IsWhiteSpace(text[index + 1])
                && !char.IsHighSurrogate(text[index]))
            {
                result.Append(BreakOpportunity);
            }
        }

        return result.ToString();
    }

    public static string RemoveBreaks(string text)
    {
        return text.Replace(BreakOpportunity.ToString(), string.Empty, StringComparison.Ordinal);
    }

    private static void Show(SelectableTextBlock block, AvaloniaPropertyChangedEventArgs e)
    {
        var text = e.GetNewValue<string?>();
        block.Text = text is null ? null : AddBreaks(text);
        AutomationProperties.SetName(block, text);
        if (e.GetOldValue<string?>() is null)
        {
            block.CopyingToClipboard -= OnCopying;
            block.CopyingToClipboard += OnCopying;
        }
    }

    private static void OnCopying(object? sender, RoutedEventArgs e)
    {
        if (sender is not SelectableTextBlock block || TopLevel.GetTopLevel(block)?.Clipboard is not { } clipboard)
        {
            return;
        }

        e.Handled = true;
        var logger = (Application.Current as App)?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;
        clipboard.SetTextAsync(RemoveBreaks(block.SelectedText)).Forget(logger);
    }
}
