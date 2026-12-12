using System.IO.Pipelines;

namespace Overture.Proxy;

internal sealed record DuplexPipe(PipeReader Input, PipeWriter Output) : IDuplexPipe;
