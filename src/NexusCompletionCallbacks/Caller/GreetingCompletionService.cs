namespace TemporalioSamples.NexusCompletionCallbacks.Caller;

using NexusRpc.Handlers;
using Temporalio.Api.Enums.V1;
using Temporalio.Nexus;
using Temporalio.Nexus.Notifications;
using static TemporalioSamples.NexusCompletionCallbacks.IGreetingService;

// Declares a single operation that receives the outcome of a Greet operation and records it in a
// Workflow.
[NexusServiceHandler(typeof(IGreetingCompletionService))]
public class GreetingCompletionService
{
    [TemporalOperation]
    public async Task<TemporalOperationResult<OnCompleteResponse>> OnCompleteAsync(
        TemporalOperationStartContext ctx,
        ITemporalNexusClient client,
        OnCompleteRequest<GreetingOutput, IGreetingCompletionService.CallbackContext> request)
    {
        // SourceContext is optional, but this sample always attaches one.
        var operationId = request.SourceContext?.OperationId ??
            throw new InvalidOperationException("Expected CallbackContext from the caller");
        var record = request.Result switch
        {
            OnCompleteRequestResult<GreetingOutput>.Success success =>
                new RecordCompletionWorkflow.Input(operationId, Message: success.Value.Message),
            OnCompleteRequestResult<GreetingOutput>.Failure failure =>
                new RecordCompletionWorkflow.Input(operationId, Error: failure.Value.Message),
            _ => throw new InvalidOperationException($"Unexpected result {request.Result}"),
        };
        // UseExisting reuses the workflow if the callback is redelivered while it's still running.
        await client.StartWorkflowAsync(
            (RecordCompletionWorkflow wf) => wf.RunAsync(record),
            new() { Id = $"on-complete-{operationId}", IdConflictPolicy = WorkflowIdConflictPolicy.UseExisting });
        return TemporalOperationResult<OnCompleteResponse>.SyncResult(new OnCompleteResponse());
    }
}
