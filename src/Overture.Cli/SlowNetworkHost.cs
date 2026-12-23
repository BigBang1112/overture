using System.ComponentModel;

namespace Overture.Cli;

/// <summary>One host's limits as agents give them to set_slow_network.</summary>
internal sealed record SlowNetworkHost(
    [property: Description("A host name such as api.example.com, or *.example.com for every host under the domain.")]
    string Host,
    [property: Description("Milliseconds added to each request, or 0 for none.")] int LatencyMs = 0,
    [property: Description("The most kilobits per second the server can send, or 0 for no limit.")] int DownloadKbps = 0,
    [property: Description("The most kilobits per second the client can send, or 0 for no limit.")] int UploadKbps = 0);
