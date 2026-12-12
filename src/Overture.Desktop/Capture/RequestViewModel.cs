using System.ComponentModel;
using System.Globalization;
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

    /// <summary>An estimate of the memory this capture holds, for the desktop's capture budget.</summary>
    public long RetainedBytes => EstimateSize(Capture);

    public void Update(CapturedExchange snapshot)
    {
        Capture = snapshot;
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

    private static long EstimateSize(CapturedExchange capture)
    {
        long size = 512 + (capture.Url.Length * 2);
        size += capture.RequestBody?.Preview.Length ?? 0;
        size += capture.ResponseBody?.Preview.Length ?? 0;
        foreach (var header in capture.RequestHeaders.Concat(capture.ResponseHeaders))
        {
            size += 64 + ((header.Name.Length + header.Value.Length) * 2);
        }

        return size;
    }
}
