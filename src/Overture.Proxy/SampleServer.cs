namespace Overture.Proxy;

/// <summary>A loopback origin for Test capture, so users can check capture without an external site.</summary>
internal static class SampleServer
{
    public static Task HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(
            new
            {
                message = "Overture test capture",
                method = context.Request.Method,
                path = context.Request.Path.Value,
                receivedAt = DateTimeOffset.UtcNow
            },
            context.RequestAborted);
    }
}
