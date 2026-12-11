namespace Overture.Proxy;

/// <summary>The loopback ports Kestrel bound, known once the server has started.</summary>
internal sealed class ProxyEndpoints
{
    public int ProxyPort { get; set; }

    public int SamplePort { get; set; }
}
