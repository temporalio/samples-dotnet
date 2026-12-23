using Temporalio.Activities;
using Temporalio.Client;
using Temporalio.Exceptions;
using Temporalio.Worker;
using TemporalioSamples.Saga;
using Xunit;
using Xunit.Abstractions;

namespace TemporalioSamples.Tests.Saga;

public class SagaWorkflowTests : WorkflowEnvironmentTestBase
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);
    private static readonly string[] ExpectedCompletedActivities =
    {
        "Withdraw",
        "Deposit",
        "DepositCompensation",
        "WithdrawCompensation",
    };

    public SagaWorkflowTests(ITestOutputHelper output, WorkflowEnvironment env)
        : base(output, env)
    {
    }

    [Fact]
    public async Task RunAsync_WhenActivityFails_ExecutesCompensations()
    {
        using var worker = new TemporalWorker(
            Client,
            new TemporalWorkerOptions($"tq-{Guid.NewGuid()}").
                AddWorkflow<SagaWorkflow>().
                AddAllActivities(typeof(Activities), null));

        await worker.ExecuteAsync(async () =>
        {
            var handle = await StartWorkflowAsync(worker);
            var failure = await Assert.ThrowsAsync<WorkflowFailedException>(
                () => handle.GetResultAsync().WaitAsync(TestTimeout));

            var activityFailure = Assert.IsType<ActivityFailureException>(failure.InnerException);
            var applicationFailure = Assert.IsType<ApplicationFailureException>(activityFailure.InnerException);
            Assert.Equal("Simulated failure", applicationFailure.Message);
            await AssertCompensationOrderAsync(handle);
        });
    }

    [Fact]
    public async Task RunAsync_WhenCanceled_ExecutesCompensations()
    {
        await WithCanceledWorkflowAsync((handle, _) => AssertCompensationOrderAsync(handle));
    }

    [Fact]
    public async Task RunAsync_WhenCanceledDuringCompensation_CompletesCompensations()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Hold the first compensation open so cancellation arrives while compensating.
        [Activity("DepositCompensation")]
        async Task MockDepositCompensationAsync(TransferDetails transfer)
        {
            started.TrySetResult();
            await release.Task;
        }

        using var worker = new TemporalWorker(
            Client,
            new TemporalWorkerOptions($"tq-{Guid.NewGuid()}").
                AddWorkflow<SagaWorkflow>().
                AddActivity(Activities.Withdraw).
                AddActivity(Activities.Deposit).
                AddActivity(Activities.StepWithError).
                AddActivity(Activities.WithdrawCompensation).
                AddActivity(MockDepositCompensationAsync));

        await worker.ExecuteAsync(async () =>
        {
            var handle = await StartWorkflowAsync(worker);

            try
            {
                await started.Task.WaitAsync(TestTimeout);
                await handle.CancelAsync();
                release.TrySetResult();

                // StepWithError started the compensation, so it remains the workflow failure.
                var failure = await Assert.ThrowsAsync<WorkflowFailedException>(
                    () => handle.GetResultAsync().WaitAsync(TestTimeout));
                Assert.IsType<ActivityFailureException>(failure.InnerException);
                await AssertCompensationOrderAsync(handle);
            }
            finally
            {
                // Release the test activity even if a test assertion fails.
                release.TrySetResult();
            }
        });
    }

    [Fact]
    public async Task RunAsync_WhenCanceled_PropagatesOriginalCancellation()
    {
        await WithCanceledWorkflowAsync(async (handle, failure) =>
        {
            Assert.IsType<CanceledFailureException>(failure.InnerException);

            // The original cancellation remains the terminal workflow outcome.
            var history = await handle.FetchHistoryAsync();
            Assert.NotNull(history.Events.Last().WorkflowExecutionCanceledEventAttributes);
        });
    }

    [Theory]
    // DepositCompensation also runs for a cancelled Withdraw, because it is registered before Deposit starts
    [InlineData("Withdraw", new[] { "Withdraw", "DepositCompensation", "WithdrawCompensation" })]
    [InlineData("Deposit", new[] { "Withdraw", "Deposit", "DepositCompensation", "WithdrawCompensation" })]
    public async Task RunAsync_WhenCanceledDuringTransferStep_CompensatesAfterStepEnds(
        string heldActivity, string[] expectedActivities)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task HoldAsync()
        {
            started.TrySetResult();
            await release.Task;
        }

        // Neither mock heartbeats, so it keeps running after the cancellation
        [Activity("Withdraw")]
        Task MockWithdrawAsync(TransferDetails transfer) => HoldAsync();

        [Activity("Deposit")]
        Task MockDepositAsync(TransferDetails transfer) => HoldAsync();

        var options = new TemporalWorkerOptions($"tq-{Guid.NewGuid()}").
            AddWorkflow<SagaWorkflow>().
            AddActivity(Activities.StepWithError).
            AddActivity(Activities.WithdrawCompensation).
            AddActivity(Activities.DepositCompensation);
        if (heldActivity == "Withdraw")
        {
            options.AddActivity(MockWithdrawAsync).AddActivity(Activities.Deposit);
        }
        else
        {
            options.AddActivity(Activities.Withdraw).AddActivity(MockDepositAsync);
        }

        using var worker = new TemporalWorker(Client, options);
        await worker.ExecuteAsync(async () =>
        {
            var handle = await StartWorkflowAsync(worker);

            try
            {
                await started.Task.WaitAsync(TestTimeout);
                await handle.CancelAsync();
                await WaitForCancellationHandledAsync(handle);

                // The step is still running, so no compensation may be scheduled yet
                var history = await handle.FetchHistoryAsync();
                Assert.DoesNotContain(
                    history.Events,
                    e => e.ActivityTaskScheduledEventAttributes?.ActivityType.Name.EndsWith(
                        "Compensation", StringComparison.Ordinal) == true);

                release.TrySetResult();
                var failure = await Assert.ThrowsAsync<WorkflowFailedException>(
                    () => handle.GetResultAsync().WaitAsync(TestTimeout));
                Assert.IsType<CanceledFailureException>(failure.InnerException);
                await AssertCompensationOrderAsync(handle, expectedActivities);
            }
            finally
            {
                release.TrySetResult();
            }
        });
    }

    private static Task WaitForCancellationHandledAsync(WorkflowHandle handle) =>
        AssertMore.EventuallyAsync(async () =>
        {
            var history = await handle.FetchHistoryAsync();
            var requested = Assert.Single(
                history.Events, e => e.WorkflowExecutionCancelRequestedEventAttributes != null);
            Assert.Contains(
                history.Events,
                e => e.EventId > requested.EventId && e.WorkflowTaskCompletedEventAttributes != null);
        });

    private static async Task AssertCompensationOrderAsync(
        WorkflowHandle handle, string[]? expectedActivities = null)
    {
        // Read completed activity names from the server history, in completion order.
        var history = await handle.FetchHistoryAsync();
        var activityNames = history.Events.
            Where(evt => evt.ActivityTaskScheduledEventAttributes is not null).
            ToDictionary(evt => evt.EventId, evt => evt.ActivityTaskScheduledEventAttributes!.ActivityType.Name);
        var completedActivities = history.Events.
            Where(evt => evt.ActivityTaskCompletedEventAttributes is not null).
            Select(evt => activityNames[evt.ActivityTaskCompletedEventAttributes!.ScheduledEventId]).
            ToArray();

        Assert.Equal(expectedActivities ?? ExpectedCompletedActivities, completedActivities);
    }

    private async Task WithCanceledWorkflowAsync(
        Func<WorkflowHandle, WorkflowFailedException, Task> assertResult)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Hold the final activity open so cancellation occurs only after both
        // forward activities have completed, without relying on timing or sleeps.
        [Activity("StepWithError")]
        async Task MockStepWithErrorAsync(TransferDetails transfer)
        {
            started.TrySetResult();
            await release.Task;
        }

        using var worker = new TemporalWorker(
            Client,
            new TemporalWorkerOptions($"tq-{Guid.NewGuid()}").
                AddWorkflow<SagaWorkflow>().
                AddActivity(Activities.Withdraw).
                AddActivity(Activities.Deposit).
                AddActivity(Activities.WithdrawCompensation).
                AddActivity(Activities.DepositCompensation).
                AddActivity(MockStepWithErrorAsync));

        await worker.ExecuteAsync(async () =>
        {
            var handle = await StartWorkflowAsync(worker);

            try
            {
                await started.Task.WaitAsync(TestTimeout);
                await handle.CancelAsync();
                var failure = await Assert.ThrowsAsync<WorkflowFailedException>(
                    () => handle.GetResultAsync().WaitAsync(TestTimeout));

                await assertResult(handle, failure);
            }
            finally
            {
                // Release the test activity even if a test assertion fails.
                release.TrySetResult();
            }
        });
    }

    private Task<WorkflowHandle<SagaWorkflow>> StartWorkflowAsync(TemporalWorker worker) =>
        Client.StartWorkflowAsync(
            (SagaWorkflow workflow) => workflow.RunAsync(new TransferDetails(100, "from", "to", "test")),
            new(id: $"wf-{Guid.NewGuid()}", taskQueue: worker.Options.TaskQueue!));
}
