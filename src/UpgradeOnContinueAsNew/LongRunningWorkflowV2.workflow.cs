using Temporalio.Common;
using Temporalio.Workflows;

namespace TemporalioSamples.UpgradeOnContinueAsNew;

/// <summary>
/// The second version. It checks each item before it processes it. The extra activity would
/// break a replay of a run started by version 1. No patch is needed, because such a run
/// stays on version 1.
/// </summary>
[Workflow("LongRunningWorkflow", VersioningBehavior = VersioningBehavior.Pinned)]
public class LongRunningWorkflowV2
{
    private readonly Queue<string> pending;
    private int processedCount;
    private bool finish;

    [WorkflowInit]
    public LongRunningWorkflowV2(LongRunningWorkflowState state)
    {
        processedCount = state.ProcessedCount;
        pending = new(state.Pending);
    }

    [WorkflowQuery]
    public int ProcessedCount => processedCount;

    private static bool ShouldContinueAsNew =>
        Workflow.TargetWorkerDeploymentVersionChanged || Workflow.ContinueAsNewSuggested;

    [WorkflowRun]
    public async Task<int> RunAsync(LongRunningWorkflowState state)
    {
        while (true)
        {
            await Workflow.WaitConditionAsync(() => pending.Count > 0 || finish || ShouldContinueAsNew);

            if (ShouldContinueAsNew && !finish)
            {
                await Workflow.WaitConditionAsync(() => Workflow.AllHandlersFinished);

                var nextState = new LongRunningWorkflowState(processedCount, pending.ToArray());
                throw Workflow.CreateContinueAsNewException(
                    (LongRunningWorkflowV2 wf) => wf.RunAsync(nextState),
                    new() { InitialVersioningBehavior = InitialVersioningBehavior.AutoUpgrade });
            }

            if (!pending.TryDequeue(out var item))
            {
                return processedCount;
            }

            var checkedItem = await Workflow.ExecuteActivityAsync(
                (MyActivities act) => act.CheckItem(item),
                new() { StartToCloseTimeout = TimeSpan.FromMinutes(1) });
            await Workflow.ExecuteActivityAsync(
                (MyActivities act) => act.ProcessItem(checkedItem),
                new() { StartToCloseTimeout = TimeSpan.FromMinutes(1) });
            processedCount++;
        }
    }

    [WorkflowSignal]
    public async Task SubmitAsync(string item) => pending.Enqueue(item);

    [WorkflowSignal]
    public async Task WakeUpAsync()
    {
    }

    [WorkflowSignal]
    public async Task FinishAsync() => finish = true;
}
