namespace Overture.Desktop.Sharing;

/// <summary>Where a name appears, since a name like <c>key</c> means a secret in some places and not in others.</summary>
internal enum NameContext
{
    /// <summary>An HTTP header name.</summary>
    Header,

    /// <summary>A URL query parameter or a form field.</summary>
    Query,

    /// <summary>A JSON property name.</summary>
    Json,

    /// <summary>An XML element or attribute name.</summary>
    Xml
}
