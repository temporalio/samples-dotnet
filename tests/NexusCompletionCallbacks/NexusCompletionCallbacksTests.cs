namespace TemporalioSamples.Tests.NexusCompletionCallbacks;

using Temporalio.Client;
using Temporalio.Converters;
using Temporalio.Exceptions;
using Temporalio.Nexus;
using Temporalio.Nexus.Notifications;
using Temporalio.Testing;
using Temporalio.Worker;
using TemporalioSamples.NexusCompletionCallbacks;
using TemporalioSamples.NexusCompletionCallbacks.Caller;
using TemporalioSamples.NexusCompletionCallbacks.Handler;
using Xunit;
using Xunit.Abstractions;
using static TemporalioSamples.NexusCompletionCallbacks.IGreetingService;

public class NexusCompletionCallbacksTests(ITestOutputHelper output) : TestBase(output)
{
    [Fact]
    public async Task RunAsync_CompletionCallback_ReceivesOperationResult()
    {
        await using var env = await WorkflowEnvironment.StartLocalAsync(new()
        {
            DevServerOptions = new()
            {
                DownloadVersion = "v1.10.5-nexus-handler-callbacks",
                ExtraArgs =
                    [
                        "--dynamic-config-value",
                        "activity.enableCallbacks=true"
                    ],
            },
        });

        var endpoint = $"endpoint-{Guid.NewGuid()}";
        var handlerTaskQueue = $"handler-tq-{Guid.NewGuid()}";
        var completionTaskQueue = $"completion-tq-{Guid.NewGuid()}";
        await env.CreateNexusEndpointAsync(endpoint, handlerTaskQueue);

        using var handlerWorker = new TemporalWorker(
            env.Client,
            new TemporalWorkerOptions(handlerTaskQueue).
                AddNexusService(new GreetingService()).
                AddActivity(GreetingActivities.CreateGreetingAsync));
        using var completionWorker = new TemporalWorker(
            env.Client,
            new TemporalWorkerOptions(completionTaskQueue).
                AddNexusService(new GreetingCompletionService()).
                AddWorkflow<RecordCompletionWorkflow>());
        await handlerWorker.ExecuteAsync(() => completionWorker.ExecuteAsync(async () =>
        {
            var operationId = $"op-{Guid.NewGuid()}";
            await env.Client.CreateNexusClient<IGreetingService>(endpoint).StartNexusOperationAsync(
                svc => svc.Greet(new("Test")),
                new NexusOperationOptions<GreetingOutput>(operationId)
                {
                    ScheduleToCloseTimeout = TimeSpan.FromSeconds(10),
                    CompletionCallbacks = new CompletionCallbackCollection<GreetingOutput>.Builder
                    {
                        {
                            (IGreetingCompletionService svc, OnCompleteRequest<GreetingOutput, IGreetingCompletionService.CallbackContext> req) =>
                                svc.OnComplete(req),
                            completionTaskQueue,
                            new IGreetingCompletionService.CallbackContext(operationId)
                        },
                    }.Build(),
                });

            // The callback starts the record workflow, so wait for it to exist and complete.
            var handle = env.Client.GetWorkflowHandle<RecordCompletionWorkflow>($"on-complete-{operationId}");
            await AssertMore.EventuallyAsync(async () =>
            {
                try
                {
                    await handle.GetResultAsync();
                }
                catch (RpcException e) when (e.Code == RpcException.StatusCode.NotFound)
                {
                    Assert.Fail("record workflow not started yet");
                }
            });

            // The start event holds the delivered outcome.
            var started = (await handle.FetchHistoryAsync()).Events.First();
            var input = await env.Client.Options.DataConverter.ToValueAsync<RecordCompletionWorkflow.Input>(
                started.WorkflowExecutionStartedEventAttributes.Input.Payloads_[0]);
            Assert.Equal(new RecordCompletionWorkflow.Input(operationId, Message: "Hello, Test!"), input);
        }));
    }
}
