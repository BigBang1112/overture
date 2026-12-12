namespace Overture.Desktop.Inspector;

/// <summary>How decoding a content-encoded body went.</summary>
internal enum DecodeOutcome
{
    Unsupported,
    Complete,
    Partial,
    TooLarge
}
