namespace TemporalioSamples.Tests.UpgradeOnContinueAsNew;

using Temporalio.Client;
using TemporalioSamples.UpgradeOnContinueAsNew;
using Xunit;
using Xunit.Abstractions;

public class UpgradeOnContinueAsNewTests : WorkflowEnvironmentTestBase
{
    public UpgradeOnContinueAsNewTests(ITestOutputHelper output, WorkflowEnvironment env)
        : base(output, env)
    {
    }

    [Fact]
    public async Task RunDemoAsync_NewBuildBecomesCurrent_NextRunUsesNewBuild()
    {
        using var cts = new CancellationTokenSource();

        var workerV1Task = Task.Run(() => WorkerV1.RunAsync(Client, cts.Token));
        var workerV2Task = Task.Run(() => WorkerV2.RunAsync(Client, cts.Token));

        try
        {
            var processedCount = await Program.RunDemoAsync(new TemporalClient(Client.Connection, Client.Options));

            // Each build processed one item, so a count of 2 shows that the state was carried over
            Assert.Equal(2, processedCount);
        }
        finally
        {
            await cts.CancelAsync();

            try
            {
                await Task.WhenAll(workerV1Task, workerV2Task);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
