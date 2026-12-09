namespace TemporalioSamples.NexusCompletionCallbacks.Handler;

using NexusRpc.Handlers;
using Temporalio.Nexus;

// Declares a single operation whose backing execution is a Standalone Activity.
[NexusServiceHandler(typeof(IGreetingService))]
public class GreetingService
{
    [TemporalOperation]
    public Task<TemporalOperationResult<IGreetingService.GreetingOutput>> GreetAsync(
        TemporalOperationStartContext ctx,
        ITemporalNexusClient client,
        IGreetingService.GreetingInput input) =>
        client.StartActivityAsync(
            () => GreetingActivities.CreateGreetingAsync(input),
            new()
            {
                Id = $"greeting-{input.Name}",
                StartToCloseTimeout = TimeSpan.FromSeconds(10),
            });
}
