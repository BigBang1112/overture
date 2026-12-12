using System.Text.Json;

namespace Overture.Proxy;

/// <summary>A loopback origin for Test capture, so users can check capture without an external site.</summary>
internal static class SampleServer
{
    public static async Task HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "application/json; charset=utf-8";

        // Written directly rather than serialized, so the proxy needs no reflection to answer.
        await using var json = new Utf8JsonWriter(context.Response.BodyWriter);
        json.WriteStartObject();
        json.WriteString("message", "Overture test capture");
        json.WriteString("method", context.Request.Method);
        json.WriteString("path", context.Request.Path.Value);
        json.WriteString("receivedAt", DateTimeOffset.UtcNow);
        json.WriteEndObject();
        await json.FlushAsync(context.RequestAborted);
    }
}
