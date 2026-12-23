using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Rules;

namespace Overture.Scripting.Api;

/// <summary>What requests and responses have in common: header fields and, when Overture can offer it, a body.</summary>
public abstract class Message
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private readonly byte[]? _original;
    private readonly int _bodyLimit;
    private byte[]? _body;

    /// <param name="body">The original body, or <see langword="null"/> when Overture does not offer it.</param>
    /// <param name="bodyLimit">The largest body the rule can set, in bytes.</param>
    private protected Message(IEnumerable<CapturedHeader> headers, byte[]? body, int bodyLimit)
    {
        Headers = new Headers(headers);
        _original = body;
        _body = body?.ToArray();
        _bodyLimit = bodyLimit;
    }

    /// <summary>
    /// The header fields. Rules cannot change fields that frame or route the message, such as <c>Host</c>,
    /// <c>Content-Length</c>, <c>Transfer-Encoding</c> and <c>Connection</c>; Overture sets <c>Content-Length</c>
    /// itself when a rule replaces the body.
    /// </summary>
    public Headers Headers { get; }

    /// <summary>The largest body the rule can set, in bytes.</summary>
    private protected int BodyLimit => _bodyLimit;

    /// <summary>Whether <see cref="Body"/> is available.</summary>
    public bool HasBody => _body is not null;

    /// <summary>
    /// The body as sent on the wire, still compressed if <c>Content-Encoding</c> says so. It is <see langword="null"/>
    /// when the body is larger than the body limit in Overture's Rules workspace (16 MB unless changed), has no
    /// <c>Content-Length</c>, or the message cannot have one; those bodies pass through unchanged. Set it, or change
    /// its bytes, to replace the body with one of up to the same limit.
    /// </summary>
    public byte[]? Body
    {
        get => _body;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_body is null)
            {
                throw new InvalidOperationException(
                    "Overture does not offer this body to rules: it is larger than the body limit in the Rules " +
                    "workspace, has no Content-Length, or the message cannot have one.");
            }

            if (value.Length > _bodyLimit)
            {
                throw new ArgumentException(
                    $"Rules can set bodies of up to {RuleLimits.Describe(_bodyLimit)}. Raise the body limit in the " +
                    "Rules workspace for larger ones.", nameof(value));
            }

            _body = value;
        }
    }

    /// <summary>The body as UTF-8 text; setting it replaces the body with the text's UTF-8 bytes.</summary>
    /// <exception cref="InvalidOperationException">The body is compressed, or is not UTF-8 text.</exception>
    public string? BodyText
    {
        get
        {
            if (_body is null)
            {
                return null;
            }

            var coding = Headers["Content-Encoding"];
            if (coding is not null && !string.Equals(coding, "identity", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"The body is encoded with {coding}. Read Body for the raw bytes, or remove Content-Encoding " +
                    "from the request so the server answers uncompressed.");
            }

            try
            {
                return StrictUtf8.GetString(_body);
            }
            catch (DecoderFallbackException exception)
            {
                throw new InvalidOperationException("The body is not UTF-8 text. Read Body for the raw bytes.", exception);
            }
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Body = Encoding.UTF8.GetBytes(value);
        }
    }

    /// <summary>The body to send instead of the original, or <see langword="null"/> if the rule left it as it was.</summary>
    internal byte[]? ReplacedBody
    {
        get
        {
            if (_body is null || (_original is not null && _body.AsSpan().SequenceEqual(_original)))
            {
                return null;
            }

            return _body;
        }
    }
}
