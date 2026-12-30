using Temporalio.Common;
using Temporalio.Workflows;

namespace TemporalioSamples.UpgradeOnContinueAsNew;

/// <summary>
/// A long-running workflow that takes items by signal and processes them one at a time.
/// It is pinned, so a run stays on the build it started on. It moves to a newer build by
/// continuing as new.
///
/// The version in the class name only shows how the code changes. Real code has one class
/// and deploys it as a new build.
/// </summary>
[Workflow("LongRunningWorkflow", VersioningBehavior = VersioningBehavior.Pinned)]
public class LongRunningWorkflowV1
{
    private readonly Queue<string> pending;
    private int processedCount;
    private bool finish;

    // A signal can arrive before RunAsync starts, for example right after a continue-as-new.
    // The constructor loads the state so that it is ready for the signal handlers.
    [WorkflowInit]
    public LongRunningWorkflowV1(LongRunningWorkflowState state)
    {
        processedCount = state.ProcessedCount;
        pending = new(state.Pending);
    }

    [WorkflowQuery]
    public int ProcessedCount => processedCount;

    // A newer build is the target for this workflow, or the history is long
    private static bool ShouldContinueAsNew =>
        Workflow.TargetWorkerDeploymentVersionChanged || Workflow.ContinueAsNewSuggested;

    [WorkflowRun]
    public async Task<int> RunAsync(LongRunningWorkflowState state)
    {
        while (true)
        {
            await Workflow.WaitConditionAsync(() => pending.Count > 0 || finish || ShouldContinueAsNew);

            // Move before the next item, so the new build processes it. A workflow that was
            // asked to finish stays on its build.
            if (ShouldContinueAsNew && !finish)
            {
                // Continue-as-new would cut off a handler that is still running
                await Workflow.WaitConditionAsync(() => Workflow.AllHandlersFinished);

                // AutoUpgrade starts the next run on the new build. That run is then pinned again.
                // The run is started by workflow name, so the new build uses its own class.
                var nextState = new LongRunningWorkflowState(processedCount, pending.ToArray());
                throw Workflow.CreateContinueAsNewException(
                    (LongRunningWorkflowV1 wf) => wf.RunAsync(nextState),
                    new() { InitialVersioningBehavior = InitialVersioningBehavior.AutoUpgrade });
            }

            if (!pending.TryDequeue(out var item))
            {
                return processedCount;
            }

            await Workflow.ExecuteActivityAsync(
                (MyActivities act) => act.ProcessItem(item),
                new() { StartToCloseTimeout = TimeSpan.FromMinutes(1) });
            processedCount++;
        }
    }

    [WorkflowSignal]
    public async Task SubmitAsync(string item) => pending.Enqueue(item);

    [WorkflowSignal]
    public async Task WakeUpAsync()
    {
        // Nothing to do. An idle workflow cannot see a new build until a signal wakes it up.
    }

    [WorkflowSignal]
    public async Task FinishAsync() => finish = true;
}
