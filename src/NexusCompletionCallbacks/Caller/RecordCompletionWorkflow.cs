namespace TemporalioSamples.NexusCompletionCallbacks.Caller;

using Microsoft.Extensions.Logging;
using Temporalio.Workflows;

[Workflow]
public class RecordCompletionWorkflow
{
    [WorkflowRun]
    public Task RunAsync(Input input)
    {
        if (input.Error is null)
        {
            Workflow.Logger.LogInformation(
                "Operation {OperationId} succeeded: {Message}", input.OperationId, input.Message);
        }
        else
        {
            Workflow.Logger.LogInformation(
                "Operation {OperationId} failed: {Error}", input.OperationId, input.Error);
        }
        return Task.CompletedTask;
    }

    public record Input(string OperationId, string? Message = null, string? Error = null);
}
