using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Overture.Desktop.Logging;

/// <summary>
/// Formats log entries as JSON lines in the same shape as the proxy's JSON console output. Exceptions are
/// reduced to their type name because messages can contain captured URLs.
/// </summary>
internal sealed class FileLogger(string category, FileLoggerProvider provider) : ILogger
{
    public static string FormatDropped(long count)
    {
        return Format(
            "Overture.Desktop.Logging", LogLevel.Warning, default,
            string.Create(CultureInfo.InvariantCulture, $"Dropped {count} log lines because the log queue was full"),
            [new KeyValuePair<string, object?>("Count", count)], exceptionType: null);
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return logLevel >= LogLevel.Information;
    }

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var properties = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
        provider.Write(Format(category, logLevel, eventId, formatter(state, null), properties, exception?.GetType().FullName));
    }

    private static string Format(
        string category,
        LogLevel logLevel,
        EventId eventId,
        string message,
        IReadOnlyList<KeyValuePair<string, object?>> properties,
        string? exceptionType)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("Timestamp", DateTimeOffset.UtcNow);
            writer.WriteNumber("EventId", eventId.Id);
            writer.WriteString("LogLevel", logLevel.ToString());
            writer.WriteString("Category", category);
            writer.WriteString("Message", message);
            if (exceptionType is not null)
            {
                writer.WriteString("ExceptionType", exceptionType);
            }

            writer.WriteStartObject("State");
            foreach (var (key, value) in properties)
            {
                if (key == "{OriginalFormat}")
                {
                    continue;
                }

                switch (value)
                {
                    case null:
                        writer.WriteNull(key);
                        break;
                    case bool flag:
                        writer.WriteBoolean(key, flag);
                        break;
                    case int or long or short or byte or uint or ulong or double or float or decimal:
                        writer.WritePropertyName(key);
                        writer.WriteRawValue(Convert.ToString(value, CultureInfo.InvariantCulture)!);
                        break;
                    default:
                        writer.WriteString(key, Convert.ToString(value, CultureInfo.InvariantCulture));
                        break;
                }
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
