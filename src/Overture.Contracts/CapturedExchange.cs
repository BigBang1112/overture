namespace Overture.Contracts;

public sealed record CapturedExchange(string Method, string Url, int StatusCode) : ProxyEvent;
