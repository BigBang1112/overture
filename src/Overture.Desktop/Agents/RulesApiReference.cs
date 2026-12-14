namespace Overture.Desktop.Agents;

/// <summary>The rules script API, as agents read it before proposing a script.</summary>
internal static class RulesApiReference
{
    public const string Text = """
        A rules script is C# script (.csx, C# 15) that Overture's proxy runs for every request and response while the
        user has Run rules on. Declare either hook, or both, as top-level methods:

            void OnRequest(Request request)    // before a request is forwarded to the server
            void OnResponse(Response response) // before a response returns to the client

        The namespaces System, System.Collections.Generic, System.Linq and System.Text are imported.

        Request: string Method; Uri Url;
            void Respond(int statusCode, IEnumerable<KeyValuePair<string, string>>? headers = null, string? body = null)
            void Respond(int statusCode, IEnumerable<KeyValuePair<string, string>>? headers, byte[]? body)
        Response: string Method and Uri Url of the request; int StatusCode.
        Both: Headers Headers; bool HasBody; byte[]? Body; string? BodyText (UTF-8).

        Headers: names compare case-insensitively.
            string? this[string name]    get: values joined by ", ", or null; set: replaces all, null removes
            IEnumerable<string> GetValues(string name)
            bool Contains(string name)
            void Set(string name, string value)
            void Add(string name, string value)
            bool Remove(string name)
            enumerable as KeyValuePair<string, string>
        Rules can't change Host, Content-Length, Transfer-Encoding or Connection; Overture sets Content-Length when a
        rule replaces the body.

        Body is the body as sent on the wire, still compressed if Content-Encoding says so. It is null when the body
        is larger than the body limit (16 MB unless the user changed it), has no Content-Length, or the message can't
        have one; those pass through unchanged. Setting Body or BodyText replaces the body. Reading BodyText throws for
        compressed or non-UTF-8 bodies.

        Respond answers the request itself, so it never reaches the server: for fake endpoints, error responses, or an
        API that is down. Give a final status from 200 to 599, header fields (a Dictionary<string, string> works), and
        a body; text is sent as UTF-8, as text/plain unless the headers set Content-Type. Overture sets
        Content-Length, and the same managed fields can't be set. The last call wins, and OnResponse doesn't run for
        the answer. For example:

            if (request.Url.Host == "api.example.com" && request.Url.AbsolutePath == "/v1/items")
            {
                request.Respond(200, new Dictionary<string, string> { ["Content-Type"] = "application/json" }, "[]");
            }

        A hook that throws, runs longer than 2 seconds, or makes a change Overture can't apply leaves the message
        unchanged, and the capture records why. Keep hooks fast and narrow: check the host or path before changing
        anything, because they run for all traffic.
        """;
}
