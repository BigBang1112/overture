using System.ComponentModel;
using System.Globalization;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Capture;

/// <summary>One row in the request list, updated in place as new snapshots of its exchange arrive.</summary>
internal sealed class RequestViewModel(CapturedExchange capture) : INotifyPropertyChanged
{
    private const string ProcessFilterPrefix = "process:";
    private const string UnknownProcess = "Unknown";
    private const string FailedStatus = "Failed";

    public event PropertyChangedEventHandler? PropertyChanged;

    public CapturedExchange Capture { get; private set; } = capture;

    public string Method => Capture.Method;

    /// <summary>The method again for methods longer than the standard ones, which the list trims.</summary>
    public string? MethodTip => Method.Length > "OPTIONS".Length ? Method : null;

    public string Url => Capture.Url;
    public string ProcessText => Capture.ClientProcess switch
    {
        { Name: { Length: > 0 } name } => name,
        _ => UnknownProcess
    };


    public string StatusText => Capture switch
    {
        { State: CaptureState.Failed, FailureKind: FailureKind.ClientClosed } => "Aborted",
        { State: CaptureState.Failed, FailureKind: FailureKind.ServerClosed } => "Dropped",
        { State: CaptureState.Failed, FailureKind: FailureKind.TimedOut } => "Timeout",
        { State: CaptureState.Failed } => FailedStatus,
        { StatusCode: { } code } => code.ToString(CultureInfo.InvariantCulture),
        _ => "…"
    };

    /// <summary>Why the exchange failed, which the status only hints at.</summary>
    public string? StatusTip => Capture.Failure;

    /// <summary>Whether the exchange failed or its status is 400 or above, which the list shows in the error color.</summary>
    public bool IsError => Capture is { State: CaptureState.Failed } or { StatusCode: >= 400 };

    /// <summary>
    /// Whether the list mutes this row: a decrypted tunnel that didn't fail. Its requests have rows of their own, or it
    /// carried none. Tunnels that weren't decrypted are the only record of their traffic, so they stay prominent.
    /// </summary>
    public bool IsSecondary => Capture is { Kind: CaptureKind.Tunnel, IsInspected: true } && !IsError;

    public string DurationText => Capture.Timings.TotalMilliseconds is not null
        ? InspectorViewModel.FormatDuration(Capture.Timings.TotalMilliseconds.Value)
        : "…";

    /// <summary>The detail this request is shared with agents in, or null when it isn't shared.</summary>
    public AgentDetail? SharedDetail { get; private set; }

    public bool IsShared => SharedDetail is not null;

    public string? SharedTip => SharedDetail switch
    {
        AgentDetail.Summary => "Shared with agents: method, URL, status, and timings",
        AgentDetail.Headers => "Shared with agents: summary and headers",
        AgentDetail.HeadersAndBodies => "Shared with agents: headers and text bodies",
        _ => null
    };

    public void Update(CapturedExchange snapshot)
    {
        Capture = snapshot;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public void SetShared(AgentDetail? detail)
    {
        SharedDetail = detail;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>Whether a filter can match text in headers and bodies: any but an empty one or a process filter.</summary>
    public static bool SearchesContent(string filter)
    {
        return filter.Length > 0 && !filter.StartsWith(ProcessFilterPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="withHeaders">Whether header fields count too, as "Name: value".</param>
    public bool Matches(string filter, bool withHeaders = false)
    {
        if (filter.StartsWith(ProcessFilterPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var value = filter.AsSpan(ProcessFilterPrefix.Length).Trim();
            return value.IsEmpty || MatchesProcess(value);
        }

        return filter.Length == 0 ||
            Method.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            Url.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            StatusText.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            (Capture.State == CaptureState.Failed && FailedStatus.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
            MatchesProcess(filter.AsSpan()) ||
            Capture.Failure?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true ||
            (withHeaders && (MatchesHeaders(Capture.RequestHeaders, filter) || MatchesHeaders(Capture.ResponseHeaders, filter)));
    }

    private static bool MatchesHeaders(IReadOnlyList<CapturedHeader> headers, string filter)
    {
        foreach (var header in headers)
        {
            if (header.Value.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                $"{header.Name}: {header.Value}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchesProcess(ReadOnlySpan<char> filter)
    {
        if (int.TryParse(filter, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return Capture.ClientProcess?.Id == id;
        }

        var name = Capture.ClientProcess switch
        {
            null => UnknownProcess,
            { Name: { } processName } => processName,
            _ => string.Empty
        };
        return name.AsSpan().Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
