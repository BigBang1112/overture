namespace Overture.Desktop.Capture;

/// <summary>What became of a request looked up by ID.</summary>
internal enum CaptureLookup
{
    Found,

    /// <summary>The request was removed when the list was cleared.</summary>
    Cleared,

    /// <summary>No request has had the ID.</summary>
    Unknown
}
