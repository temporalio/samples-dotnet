namespace TemporalioSamples.NexusCompletionCallbacks;

using NexusRpc;
using Temporalio.Nexus.Notifications;
using static TemporalioSamples.NexusCompletionCallbacks.IGreetingService;

// Nexus service that receives the outcome of a Greet operation.
[NexusService]
public interface IGreetingCompletionService
{
    [NexusOperation]
    OnCompleteResponse OnComplete(OnCompleteRequest<GreetingOutput, CallbackContext> request);

    // Source context the caller attaches to the completion callback.
    public record CallbackContext(string OperationId);
}
