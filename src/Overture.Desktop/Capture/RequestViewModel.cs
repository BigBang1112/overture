using System.ComponentModel;
using System.Globalization;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Capture;

/// <summary>One row in the request list, updated in place as new snapshots of its exchange arrive.</summary>
internal sealed class RequestViewModel(CapturedExchange capture) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public CapturedExchange Capture { get; private set; } = capture;

    public string Method => Capture.Method;

    /// <summary>The method again for methods longer than the standard ones, which the list trims.</summary>
    public string? MethodTip => Method.Length > "OPTIONS".Length ? Method : null;

    public string Url => Capture.Url;

    public string StatusText => Capture switch
    {
        { State: CaptureState.Failed } => "Failed",
        { StatusCode: { } code } => code.ToString(CultureInfo.InvariantCulture),
        _ => "…"
    };

    /// <summary>Whether the exchange failed or its status is 400 or above, which the list shows in the error color.</summary>
    public bool IsError => Capture is { State: CaptureState.Failed } or { StatusCode: >= 400 };

    public string DurationText => Capture.Timings.TotalMilliseconds is { } total
        ? InspectorViewModel.FormatDuration(total)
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

    /// <summary>The body bytes this request holds on disk.</summary>
    public long BodyBytes => (Capture.RequestBody?.Length ?? 0) + (Capture.ResponseBody?.Length ?? 0);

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

    public bool Matches(string filter)
    {
        return filter.Length == 0 ||
            Method.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            Url.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            StatusText.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            Capture.Failure?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;
    }
}
