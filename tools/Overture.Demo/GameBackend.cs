using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Overture.Demo;

/// <summary>A made-up online game's API, on localhost, for the demo to capture.</summary>
internal static class GameBackend
{
    public const int Port = 3000;

    public static readonly Uri Address = new($"http://localhost:{Port}");

    private const string Json = "application/json; charset=utf-8";

    public static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(Port));
        var app = builder.Build();
        var avatar = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "avatar.png"));

        app.MapGet("/api/players/me", () => Results.Content(
            """{"id":8142,"name":"NightOwl","level":37,"rank":"Gold II","coins":1280,"region":"eu-west"}""", Json));
        app.MapGet("/api/leaderboard", () => Results.Content(
            """{"season":4,"entries":[{"rank":1,"player":"Vexa","rating":2871},{"rank":2,"player":"Krono","rating":2794},{"rank":3,"player":"Mirelle","rating":2760}],"you":{"rank":412,"rating":1934}}""",
            Json));
        app.MapGet("/assets/avatar.png", () => Results.Bytes(avatar, "image/png"));
        app.MapGet("/api/inventory", () => Results.Content(
            """{"slots":40,"items":[{"id":"ember_blade","rarity":"epic","qty":1},{"id":"health_potion","rarity":"common","qty":12},{"id":"frost_rune","rarity":"rare","qty":3}]}""",
            Json));
        app.MapPost("/api/matchmaking/join", () => Results.Content(
            """{"ticket":"mm_5d21c","mode":"ranked","region":"eu-west","estimatedWaitSeconds":18,"status":"queued"}""",
            Json, statusCode: StatusCodes.Status202Accepted));
        app.MapGet("/api/matches/{id}", (int id) => Results.Content(
            $$"""{"error":"match_not_found","message":"Match {{id}} does not exist."}""",
            Json, statusCode: StatusCodes.Status404NotFound));
        app.MapGet("/api/news", async () =>
        {
            // One slow request, so the Time column has something to show.
            await Task.Delay(640);
            return Results.Content("""{"items":[{"title":"Season 4 patch notes","date":"2026-12-10"}]}""", Json);
        });
        app.MapPost("/api/matches/{id}/result", (int id) => Results.Content(
            $$$"""{"matchId":{{{id}}},"ratingChange":18,"newRating":1952,"rewards":{"coins":120,"xp":340}}""", Json));

        await app.StartAsync();
        return app;
    }
}
