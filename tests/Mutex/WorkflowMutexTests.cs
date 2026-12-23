namespace TemporalioSamples.Tests.Mutex;

using Temporalio.Activities;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Exceptions;
using Temporalio.Worker;
using Temporalio.Workflows;
using TemporalioSamples.Mutex;
using TemporalioSamples.Mutex.Impl;
using Xunit;
using Xunit.Abstractions;

public class WorkflowMutexTests : WorkflowEnvironmentTestBase
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    // Longer than TestTimeout, so a test cannot pass just because the lock timed out
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(1);

    public WorkflowMutexTests(ITestOutputHelper output, WorkflowEnvironment env)
        : base(output, env)
    {
    }

    [Fact]
    public async Task RunAsync_CancelledWhileHoldingLock_ReleasesOnlyAfterActivityEnds()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resourceId = $"resource-{Guid.NewGuid()}";

        // Like the sample's activity, this does not heartbeat, so it never sees the cancellation
        [Activity("UseApiThatCantBeCalledInParallel")]
        async Task MockUseApiAsync(UseApiThatCantBeCalledInParallelInput input)
        {
            if (firstStarted.TrySetResult())
            {
                await finishFirst.Task;
            }
            else
            {
                secondStarted.TrySetResult();
            }
        }

        using var worker = CreateWorker(MockUseApiAsync);
        await worker.ExecuteAsync(async () =>
        {
            try
            {
                var first = await StartWorkflowAsync(worker, resourceId);
                await firstStarted.Task.WaitAsync(TestTimeout);
                var second = await StartWorkflowAsync(worker, resourceId);
                await WaitForLockRequestAsync(second);

                await first.CancelAsync();
                await WaitForCancellationHandledAsync(first);

                // The first activity is still running, so the second must not get the lock
                await Assert.ThrowsAsync<TimeoutException>(
                    () => secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(2)));

                finishFirst.TrySetResult();
                await second.GetResultAsync().WaitAsync(TestTimeout);
                await AssertCanceledAsync(first);
            }
            finally
            {
                finishFirst.TrySetResult();
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_ClosedWhileWaitingForLock_DoesNotBreakQueue(bool terminate)
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var apiCalls = 0;
        var resourceId = $"resource-{Guid.NewGuid()}";

        [Activity("UseApiThatCantBeCalledInParallel")]
        async Task MockUseApiAsync(UseApiThatCantBeCalledInParallelInput input)
        {
            Interlocked.Increment(ref apiCalls);
            firstStarted.TrySetResult();
            await finishFirst.Task;
        }

        using var worker = CreateWorker(MockUseApiAsync);
        await worker.ExecuteAsync(async () =>
        {
            try
            {
                var first = await StartWorkflowAsync(worker, resourceId);
                await firstStarted.Task.WaitAsync(TestTimeout);
                var closed = await StartWorkflowAsync(worker, resourceId);
                await WaitForLockRequestAsync(closed);
                var next = await StartWorkflowAsync(worker, resourceId);
                await WaitForLockRequestAsync(next);

                if (terminate)
                {
                    await closed.TerminateAsync();
                }
                else
                {
                    await closed.CancelAsync();
                    await WaitForCancellationHandledAsync(closed);
                }

                finishFirst.TrySetResult();

                await first.GetResultAsync().WaitAsync(TestTimeout);
                await next.GetResultAsync().WaitAsync(TestTimeout);
                if (!terminate)
                {
                    await AssertCanceledAsync(closed);
                }

                // Only the first and next workflows called the API
                Assert.Equal(2, apiCalls);
                var mutex = Client.GetWorkflowHandle($"__wm-lock:{resourceId}");
                Assert.Equal(WorkflowExecutionStatus.Running, (await mutex.DescribeAsync()).Status);
            }
            finally
            {
                finishFirst.TrySetResult();
            }
        });
    }

    [Fact]
    public async Task LockAsync_CancelledWaiterStillRunning_HandsLockBack()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resourceId = $"resource-{Guid.NewGuid()}";

        [Activity("UseApiThatCantBeCalledInParallel")]
        async Task MockUseApiAsync(UseApiThatCantBeCalledInParallelInput input)
        {
            firstStarted.TrySetResult();
            await finishFirst.Task;
        }

        using var worker = CreateWorker(MockUseApiAsync);
        await worker.ExecuteAsync(async () =>
        {
            try
            {
                var first = await StartWorkflowAsync(worker, resourceId);
                await firstStarted.Task.WaitAsync(TestTimeout);
                var cancelled = await Client.StartWorkflowAsync(
                    (CleanupAfterCancelWorkflow wf) => wf.RunAsync(resourceId),
                    new(id: $"wf-{Guid.NewGuid()}", taskQueue: worker.Options.TaskQueue!));
                await WaitForLockRequestAsync(cancelled);
                var next = await StartWorkflowAsync(worker, resourceId);
                await WaitForLockRequestAsync(next);

                await cancelled.CancelAsync();
                await WaitForCancellationHandledAsync(cancelled);
                finishFirst.TrySetResult();

                // The cancelled workflow is still cleaning up, but must not hold the lock
                await next.GetResultAsync().WaitAsync(TestTimeout);
                await cancelled.TerminateAsync();
            }
            finally
            {
                finishFirst.TrySetResult();
            }
        });
    }

    [Fact]
    public async Task LockAsync_CancelAndGrantArriveTogether_HandsLockBack()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resourceId = $"resource-{Guid.NewGuid()}";

        [Activity("UseApiThatCantBeCalledInParallel")]
        async Task MockUseApiAsync(UseApiThatCantBeCalledInParallelInput input)
        {
            firstStarted.TrySetResult();
            await finishFirst.Task;
        }

        // The waiter has its own task queue, so its worker can stop while the others keep running
        var waiterTaskQueue = $"tq-{Guid.NewGuid()}";
        using var worker = CreateWorker(MockUseApiAsync);
        await worker.ExecuteAsync(async () =>
        {
            try
            {
                var first = await StartWorkflowAsync(worker, resourceId);
                await firstStarted.Task.WaitAsync(TestTimeout);

                using var waiterWorker = CreateWorker(MockUseApiAsync, waiterTaskQueue);
                var cancelled = await waiterWorker.ExecuteAsync(async () =>
                {
                    var handle = await StartWorkflowAsync(waiterWorker, resourceId);
                    await WaitForLockRequestAsync(handle);
                    return handle;
                });

                // With its worker stopped, the cancel and the grant both wait for its next task
                await cancelled.CancelAsync();
                finishFirst.TrySetResult();
                await WaitForLockGrantAsync(cancelled);

                using var restartedWorker = CreateWorker(MockUseApiAsync, waiterTaskQueue);
                await restartedWorker.ExecuteAsync(async () =>
                {
                    await AssertCanceledAsync(cancelled);
                    var next = await StartWorkflowAsync(worker, resourceId);
                    await next.GetResultAsync().WaitAsync(TestTimeout);
                });
            }
            finally
            {
                finishFirst.TrySetResult();
            }
        });
    }

    private static async Task AssertCanceledAsync(WorkflowHandle handle)
    {
        var failure = await Assert.ThrowsAsync<WorkflowFailedException>(
            () => handle.GetResultAsync().WaitAsync(TestTimeout));
        Assert.IsType<CanceledFailureException>(failure.InnerException);
    }

    // The only activity to complete before the lock is granted is the one that requests it
    private static Task WaitForLockRequestAsync(WorkflowHandle handle) =>
        AssertMore.EventuallyAsync(async () =>
        {
            var history = await handle.FetchHistoryAsync();
            var sent = history.Events.FirstOrDefault(e => e.ActivityTaskCompletedEventAttributes != null);
            Assert.NotNull(sent);

            // Also wait for the workflow to act on the result, so it is now waiting for the grant
            Assert.Contains(
                history.Events,
                e => e.EventId > sent.EventId && e.WorkflowTaskCompletedEventAttributes != null);
        });

    // The grant is the only signal these workflows are sent
    private static Task WaitForLockGrantAsync(WorkflowHandle handle) =>
        AssertMore.EventuallyAsync(async () =>
        {
            var history = await handle.FetchHistoryAsync();
            Assert.Contains(history.Events, e => e.WorkflowExecutionSignaledEventAttributes != null);
        });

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

    private TemporalWorker CreateWorker(
        Func<UseApiThatCantBeCalledInParallelInput, Task> useApi, string? taskQueue = null) =>
        new(
            Client,
            // No cache, so a restarted worker is not left waiting on the stopped worker's sticky queue
            new TemporalWorkerOptions(taskQueue ?? $"tq-{Guid.NewGuid()}") { MaxCachedWorkflows = 0 }.
                AddWorkflowMutex(Client).
                AddWorkflow<WorkflowWithMutex>().
                AddWorkflow<CleanupAfterCancelWorkflow>().
                AddActivity(Activities.NotifyLocked).
                AddActivity(Activities.NotifyUnlocked).
                AddActivity(useApi));

    private Task<WorkflowHandle<WorkflowWithMutex>> StartWorkflowAsync(
        TemporalWorker worker, string resourceId) =>
        Client.StartWorkflowAsync(
            (WorkflowWithMutex wf) => wf.RunAsync(new(resourceId, TimeSpan.Zero, LockTimeout)),
            new(id: $"wf-{Guid.NewGuid()}", taskQueue: worker.Options.TaskQueue!));

    [Workflow]
    public class CleanupAfterCancelWorkflow
    {
        [WorkflowRun]
        public async Task RunAsync(string resourceId)
        {
            try
            {
                await using var lockHandle = await WorkflowMutex.LockAsync(resourceId, LockTimeout);
            }
            catch (Exception e) when (TemporalException.IsCanceledException(e))
            {
                await Workflow.DelayAsync(LockTimeout, CancellationToken.None);
                throw;
            }
        }
    }
}
