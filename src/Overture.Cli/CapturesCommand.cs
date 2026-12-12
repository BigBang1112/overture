using Overture.Contracts.Agents;

namespace Overture.Cli;

/// <summary>
/// <c>overture captures</c>: the agent tools for agents that only run shell commands, with the same access checks,
/// redaction, and text, or the same JSON with <c>--json</c>.
/// </summary>
internal static class CapturesCommand
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        return args switch
        {
            ["list", .. var rest] => await ListAsync(rest, cancellationToken),
            ["get", .. var rest] => await GetAsync(rest, cancellationToken),
            ["wait", .. var rest] => await WaitAsync(rest, cancellationToken),
            _ => CliOutput.UsageError(null)
        };
    }

    private static async Task<int> ListAsync(string[] args, CancellationToken cancellationToken)
    {
        var arguments = CommandArguments.Parse(args, ["host", "status", "method", "newer-than", "before", "limit"], out var problem);
        if (arguments is null ||
            !NoneLeft(arguments, out problem) ||
            !arguments.TryNumber("status", 1, 5, out var statusClass, out problem) ||
            !arguments.TryNumber("newer-than", 0, long.MaxValue, out var newerThan, out problem) ||
            !arguments.TryNumber("before", 1, long.MaxValue, out var before, out problem) ||
            !arguments.TryNumber("limit", 1, ListCapturesRequest.MaxLimit, out var limit, out problem))
        {
            return CliOutput.UsageError(problem);
        }

        var request = new ListCapturesRequest
        {
            Host = arguments.Text("host"),
            StatusClass = (int?)statusClass,
            Method = arguments.Text("method"),
            NewerThan = newerThan,
            Before = before,
            Limit = (int)(limit ?? ListCapturesRequest.DefaultLimit)
        };
        return Write(await AgentClient.SendAsync(request, cancellationToken), arguments.Json);
    }

    private static async Task<int> GetAsync(string[] args, CancellationToken cancellationToken)
    {
        var arguments = CommandArguments.Parse(args, [], out var problem);
        if (arguments is not { Positional: [var text] } ||
            !long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return CliOutput.UsageError(problem ?? "Give one request ID, such as overture captures get 42.");
        }

        return Write(await AgentClient.SendAsync(new GetCaptureRequest(id), cancellationToken), arguments.Json);
    }

    private static async Task<int> WaitAsync(string[] args, CancellationToken cancellationToken)
    {
        var arguments = CommandArguments.Parse(args, ["host", "status", "method", "after", "timeout"], out var problem);
        if (arguments is null ||
            !NoneLeft(arguments, out problem) ||
            !arguments.TryNumber("status", 1, 5, out var statusClass, out problem) ||
            !arguments.TryNumber("after", 0, long.MaxValue, out var after, out problem) ||
            !arguments.TryNumber("timeout", 1, WaitForCaptureRequest.MaxTimeoutSeconds, out var timeout, out problem))
        {
            return CliOutput.UsageError(problem);
        }

        var request = new WaitForCaptureRequest
        {
            Host = arguments.Text("host"),
            StatusClass = (int?)statusClass,
            Method = arguments.Text("method"),
            After = after,
            TimeoutSeconds = (int)(timeout ?? WaitForCaptureRequest.DefaultTimeoutSeconds)
        };
        return Write(await AgentClient.SendAsync(request, cancellationToken), arguments.Json);
    }

    private static bool NoneLeft(CommandArguments arguments, out string? problem)
    {
        problem = arguments.Positional.Count == 0 ? null : $"Unexpected argument {arguments.Positional[0]}.";
        return problem is null;
    }

    /// <summary>Writes the result to stdout, or the problem to stderr.</summary>
    private static int Write(AgentReply reply, bool json)
    {
        switch (reply)
        {
            case CaptureList list:
                CliOutput.Out(json ? AgentResults.ListJson(list).GetRawText() : AgentResults.List(list));
                return 0;
            case CaptureDetails details:
                CliOutput.Out(json ? AgentResults.DetailsJson(details).GetRawText() : AgentResults.Details(details));
                return 0;
            default:
                CliOutput.Error(AgentResults.Problem(reply));
                return 1;
        }
    }
}
