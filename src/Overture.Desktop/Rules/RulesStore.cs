namespace Overture.Desktop.Rules;

/// <summary>Keeps the rules script as a <c>.csx</c> file in Overture's data folder.</summary>
/// <param name="filePath">The script file; see <see cref="Contracts.DataFolder.RulesScript"/>.</param>
internal sealed class RulesStore(ILogger logger, string filePath)
{
    public const string Template = """
        // Overture rules: C# that runs for the requests and responses passing through the proxy.
        // Turn on "Run rules", then save (Ctrl+S, or Cmd+S on macOS) to apply changes. If a version does not
        // compile, Overture keeps running the last one that did.
        //
        // OnRequest runs before a request is forwarded, OnResponse before a response returns to the client.
        // Change header fields with Headers, and bodies with Body or BodyText, up to the body limit set above.
        // request.Respond(status, headers, body) answers a request without sending it to the server.
        // A rule that throws, takes longer than 2 seconds, or makes a change Overture can't apply leaves the
        // message unchanged; the capture's inspector says why.

        void OnRequest(Request request)
        {
            // if (request.Url.Host == "example.com")
            // {
            //     request.Headers["X-Debug"] = "1";
            // }
        }

        void OnResponse(Response response)
        {
        }

        """;

    public string FilePath { get; } = filePath;

    /// <summary>The saved script, or the template when there is none yet.</summary>
    public string Load()
    {
        try
        {
            return File.ReadAllText(FilePath);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Template;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.RulesStorageFailed(logger, exception.GetType().FullName);
            return Template;
        }
    }

    /// <returns>Whether the script was saved.</returns>
    public bool Save(string script)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, script);
            File.Move(temporary, FilePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DesktopLog.RulesStorageFailed(logger, exception.GetType().FullName);
            return false;
        }
    }
}
