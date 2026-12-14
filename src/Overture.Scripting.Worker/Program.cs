using Overture.Contracts.Ipc.Worker;
using Overture.Scripting.Worker;

// stdout carries only protocol frames. Scripts that write to or read from the console get null streams instead, so
// they cannot corrupt the channel or consume the proxy's commands.
using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
Console.SetOut(TextWriter.Null);
Console.SetIn(TextReader.Null);

using var host = new WorkerHost(input, output, ReplacementFiles.FromArguments(args));
try
{
    await host.RunAsync(CancellationToken.None);
    return 0;
}
catch (Exception exception) when (exception is IOException or InvalidDataException)
{
    // Only the exception type: messages can quote captured data. The proxy drains stderr without logging it.
    await Console.Error.WriteLineAsync($"The rules worker channel failed with {exception.GetType().FullName}.");
    return 1;
}
