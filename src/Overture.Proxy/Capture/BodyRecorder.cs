using Overture.Contracts.Captures;

namespace Overture.Proxy.Capture;

/// <summary>Keeps the first bytes of a body and counts the rest, without holding up the transfer.</summary>
internal sealed class BodyRecorder(int previewLimit)
{
    private readonly Lock _gate = new();
    private byte[] _preview = [];
    private int _previewLength;
    private long _length;
    private bool _isComplete;

    public void Record(ReadOnlySpan<byte> data)
    {
        lock (_gate)
        {
            _length += data.Length;
            var take = Math.Min(previewLimit - _previewLength, data.Length);
            if (take <= 0)
            {
                return;
            }

            if (_previewLength + take > _preview.Length)
            {
                var size = Math.Clamp(Math.Max(_preview.Length * 2, _previewLength + take), 4096, previewLimit);
                Array.Resize(ref _preview, size);
            }

            data[..take].CopyTo(_preview.AsSpan(_previewLength));
            _previewLength += take;
        }
    }

    public void Complete()
    {
        lock (_gate)
        {
            _isComplete = true;
        }
    }

    public CapturedBody Snapshot()
    {
        lock (_gate)
        {
            return new CapturedBody(_preview.AsSpan(0, _previewLength).ToArray(), _length, _isComplete);
        }
    }
}
