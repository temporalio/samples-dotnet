namespace TemporalioSamples.NexusCompletionCallbacks;

using NexusRpc;

// Nexus service the caller starts an operation on.
[NexusService]
public interface IGreetingService
{
    [NexusOperation]
    GreetingOutput Greet(GreetingInput input);

    public record GreetingInput(string Name);

    public record GreetingOutput(string Message);
}
