# Overture

Overture is an HTTP debugging proxy for Windows, macOS, and Linux, built with .NET and Avalonia. It captures requests and responses from apps you point at it. You can inspect headers and timings, and view bodies as text, JSON, XML, or hex.

## Usage

1. Open Overture. To try it without configuring a client, click **Test capture** under **Settings → Diagnostics**, then return to **Capture**.
2. Set your client’s HTTP proxy to `127.0.0.1:8866`. If you change the port in **Settings**, use that port in your client too.
3. Select a request in **Capture** to inspect it. Check **Search headers and bodies** to find text such as a token anywhere in the captured traffic. The inspector marks the filter text where it appears. Use **Copy** to get the raw request or response, a cURL command, or a redacted summary. To give traffic to someone else or open it in browser developer tools, select requests and choose **Export as HAR…** from the list's right-click menu. Overture redacts known secrets and shows you what it redacted before you save. Use **Resend** to edit the request and send it again through the proxy.

HTTPS traffic is tunneled by default. To see the requests inside, open **Settings**, go to **HTTPS inspection**, and follow the certificate trust instructions for your client. You can exclude hosts to keep their traffic tunneled.

To test loading states and timeouts, simulate a slow network under **Settings → Slow network**. Pick a preset or set latency and bandwidth limits for all hosts or for particular hosts. Throttling starts off each time Overture starts.

The **Rules** tab lets you edit requests and responses with a C# `.csx` script. A rule can also answer a request itself with `request.Respond(status, headers, body)`, for a fake endpoint, an error to test, or an API that is down. Only run scripts you trust. They run with your user permissions.

To connect an MCP client, keep Overture running and copy the setup from **Settings** under **Agents**. Agents can see captures once you grant access. Overture redacts known secret fields. Review the preview before sharing a request. If you allow agent control, agents can pause recording and turn the slow network on and off, for example to check how your app handles a slow API. If you allow it under **Agents**, agents can also read the rules script and propose changes. A proposal waits in the **Rules** tab until you review the diff and apply it.

## Build from source

Install the .NET SDK version in [global.json](global.json) (`11.0.100`) and run these commands from the repository root.

```sh
dotnet restore Overture.slnx --locked-mode
dotnet build Overture.slnx --no-restore
dotnet run --project src/Overture.Desktop --no-build
```

After building, run the tests with this command.

```sh
dotnet test --solution Overture.slnx --no-build
```

## License

Copyright © 2026 Petr Pivoňka. Overture is licensed under the GNU Affero General Public License, version 3 only (`AGPL-3.0-only`). See [LICENSE](LICENSE).

If you distribute a modified version, keep the copyright notices and make the corresponding source available under the same license. If users interact with your modified version over a network, offer them its source too.

Third-party dependencies and bundled fonts have their own licenses.
