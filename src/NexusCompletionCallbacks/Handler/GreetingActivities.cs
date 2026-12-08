namespace TemporalioSamples.NexusCompletionCallbacks.Handler;

using Temporalio.Activities;

public static class GreetingActivities
{
    [Activity]
    public static Task<IGreetingService.GreetingOutput> CreateGreetingAsync(
        IGreetingService.GreetingInput input) =>
        Task.FromResult(new IGreetingService.GreetingOutput($"Hello, {input.Name}!"));
}
