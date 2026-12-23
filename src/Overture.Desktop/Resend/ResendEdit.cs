using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;

namespace Overture.Desktop.Resend;

/// <summary>A checked request from the Edit and resend dialog, ready to send.</summary>
/// <param name="BodyText">The edited body, or null when <paramref name="KeptBody"/> is sent instead.</param>
/// <param name="KeptBody">The captured body, sent unchanged.</param>
internal sealed record ResendEdit(
    string Method, string Url, IReadOnlyList<CapturedHeader> Headers, string? BodyText, CapturedBody? KeptBody)
{
    /// <summary>Checks the dialog's fields.</summary>
    /// <returns>What is wrong with them, or null when <paramref name="edit"/> holds the request.</returns>
    public static string? TryCreate(
        ResendDraft draft, string method, string url, string headersText, string? bodyText, out ResendEdit? edit)
    {
        edit = null;
        method = method.Trim();
        url = url.Trim();
        if (!IsToken(method))
        {
            return "The method must be a single word, such as GET or POST.";
        }

        if (method == "CONNECT")
        {
            return "Overture can't resend a CONNECT request.";
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps) || address.Host.Length == 0)
        {
            return "The URL must start with http:// or https:// and name a host.";
        }

        if (address.UserInfo.Length != 0)
        {
            return "The URL can't include a user name or password. Send credentials in a header instead.";
        }

        var failure = TryParseHeaders(headersText, out var headers);
        if (failure is not null)
        {
            return failure;
        }

        if (!draft.CanSend)
        {
            return draft.BodyNote ?? "This request can't be resent.";
        }

        edit = draft.BodyText is not null
            ? new ResendEdit(method, url, headers, bodyText ?? string.Empty, null)
            : new ResendEdit(method, url, headers, null, draft.KeptBody);
        return null;
    }

    /// <summary>Reads "Name: Value" lines, skipping blank lines and the headers Overture sets itself.</summary>
    /// <returns>What is wrong with a line, or null when <paramref name="headers"/> holds them all.</returns>
    public static string? TryParseHeaders(string text, out List<CapturedHeader> headers)
    {
        headers = [];
        var number = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            number++;
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var name = colon > 0 ? line[..colon] : string.Empty;
            if (!IsToken(name))
            {
                return $"Header line {number} needs a name, a colon and a value, such as \"Accept: text/html\".";
            }

            var value = line[(colon + 1)..].Trim(' ', '\t');
            if (value.Any(character => character is < ' ' and not '\t' or '\x7f'))
            {
                return $"Header line {number} contains a control character.";
            }

            if (!ResendRequest.IsManaged(name))
            {
                headers.Add(new CapturedHeader(name, value));
            }
        }

        return null;
    }

    public ResendRequest ToCommand(long resendId, string? bodyFile)
    {
        return new ResendRequest(resendId, Method, Url, Headers, bodyFile);
    }

    /// <summary>Writes the body for the proxy into the run's capture folder.</summary>
    /// <returns>The file, or null when there is no body.</returns>
    public async Task<string?> WriteBodyAsync(string captureFolder, CancellationToken cancellationToken)
    {
        if (BodyText is { Length: 0 } || (BodyText is null && KeptBody is null))
        {
            return null;
        }

        var folder = Path.Combine(captureFolder, ResendRequest.BodyFolder);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{Guid.NewGuid():N}.body");
        try
        {
            await using var output = new FileStream(
                file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            if (BodyText is not null)
            {
                await output.WriteAsync(Encoding.UTF8.GetBytes(BodyText), cancellationToken);
            }
            else
            {
                await using var input = KeptBody!.OpenRead()
                    ?? throw new IOException("The captured body has no file.");
                await CopyAsync(input, output, KeptBody.Length, cancellationToken);
            }

            return file;
        }
        catch
        {
            TryDelete(file);
            throw;
        }
    }

    /// <summary>Copies exactly <paramref name="length"/> bytes: what the capture describes, however long the file is.</summary>
    private static async Task CopyAsync(Stream input, Stream output, long length, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        while (length > 0)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length)), cancellationToken);
            if (read == 0)
            {
                throw new IOException("The captured body is shorter than its recorded length.");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            length -= read;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsToken(string value)
    {
        return value.Length > 0 && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || "!#$%&'*+-.^`_|~".Contains(character, StringComparison.Ordinal));
    }
}
