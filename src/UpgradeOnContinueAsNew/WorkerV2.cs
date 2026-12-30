using Temporalio.Client;
using Temporalio.Common;
using Temporalio.Worker;

namespace TemporalioSamples.UpgradeOnContinueAsNew;

public static class WorkerV2
{
    public static async Task RunAsync(ITemporalClient client, CancellationToken cancellationToken = default)
    {
        var deploymentVersion = new WorkerDeploymentVersion(Program.DeploymentName, "2.0");

        using var worker = new TemporalWorker(
            client,
            new TemporalWorkerOptions(Program.TaskQueue)
            {
                DeploymentOptions = new WorkerDeploymentOptions
                {
                    Version = deploymentVersion,
                    UseWorkerVersioning = true,
                },
            }
            .AddWorkflow<LongRunningWorkflowV2>()
            .AddAllActivities(new MyActivities()));

        Console.WriteLine($"Starting worker with version: {deploymentVersion}");
        await worker.ExecuteAsync(cancellationToken);
    }
}
