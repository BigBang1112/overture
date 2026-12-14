// Answer for the quests service while it is being rebuilt.
void OnRequest(Request request)
{
    if (request.Url.AbsolutePath == "/api/quests/daily")
    {
        request.Respond(200,
            new Dictionary<string, string> { ["Content-Type"] = "application/json" },
            """{"quests":[{"id":"q_win3","title":"Win 3 matches","reward":250},{"id":"q_craft","title":"Craft a rare item","reward":400}]}""");
    }
}

// Mark responses that went through Overture.
void OnResponse(Response response)
{
    response.Headers["X-Debug-Proxy"] = "overture";
}
