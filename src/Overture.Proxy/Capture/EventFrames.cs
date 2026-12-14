using Overture.Contracts.Captures;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Events;

namespace Overture.Proxy.Capture;

/// <summary>Serializes events for the desktop within the frame limit, leaving out what doesn't fit.</summary>
internal static class EventFrames
{
    /// <summary>
    /// Returns the event's frame payload. A capture too large to send loses its headers, then its rule runs, and says
    /// so. Returns <see langword="null"/> for an event that still doesn't fit, which the caller drops: one event lost is
    /// better than the channel, which a frame over the limit would end.
    /// </summary>
    public static byte[]? Serialize(ProxyEvent message)
    {
        var payload = ProxyFraming.SerializeEvent(message);
        if (Fits(payload))
        {
            return payload;
        }

        if (message is not CapturedExchange capture)
        {
            return null;
        }

        // Bodies are on disk, so only headers and what rules recorded can make a snapshot this large.
        var withoutHeaders = capture with
        {
            RequestHeaders = [],
            ResponseHeaders = [],
            DetailsOmitted = true
        };
        payload = ProxyFraming.SerializeEvent(withoutHeaders);
        if (Fits(payload))
        {
            return payload;
        }

        payload = ProxyFraming.SerializeEvent(withoutHeaders with { RequestRule = null, ResponseRule = null });
        return Fits(payload) ? payload : null;
    }

    private static bool Fits(byte[] payload)
    {
        return payload.Length <= ProxyFraming.MaxFrameSize;
    }
}
