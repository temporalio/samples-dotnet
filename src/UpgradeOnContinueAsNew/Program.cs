using System.CommandLine;
using Temporalio.Api.Enums.V1;
using Temporalio.Api.WorkflowService.V1;
using Temporalio.Client;
using Temporalio.Common;
using Temporalio.Common.EnvConfig;

namespace TemporalioSamples.UpgradeOnContinueAsNew;

public static class Program
{
    public const string TaskQueue = "upgrade-on-continue-as-new";
    public const string DeploymentName = "upgrade-on-continue-as-new";

    private static readonly string[] FirstItem = { "item-1" };
    private static readonly string[] SecondItem = { "item-2" };

    public static async Task<int> Main(string[] args)
    {
        // Cancellation token passed to actions is cancelled on ctrl+c
        var workerV1Command = new Command("worker-v1", "Start worker with version 1.0");
        workerV1Command.SetAction(RunWorkerV1Async);

        var workerV2Command = new Command("worker-v2", "Start worker with version 2.0");
        workerV2Command.SetAction(RunWorkerV2Async);

        var demoCommand = new Command("demo", "Run the complete upgrade demonstration");
        demoCommand.SetAction(RunDemoCommandAsync);

        var rootCommand = new RootCommand("Upgrade on continue-as-new sample")
        {
            workerV1Command,
            workerV2Command,
            demoCommand,
        };
        return await rootCommand.Parse(args).InvokeAsync();
    }

    public static async Task<int> RunDemoAsync(TemporalClient client)
    {
        // Wait for v1 worker and set as current version
        var workerV1Version = new WorkerDeploymentVersion(DeploymentName, "1.0");
        Console.WriteLine("Waiting for v1 worker to appear. Run `dotnet run worker-v1` in another terminal");
        await WaitForWorkerVersionAsync(client, workerV1Version);
        await SetCurrentVersionAsync(client, workerV1Version);

        // Start by workflow name. The client does not know which build runs the workflow.
        var handle = await client.StartWorkflowAsync(
            "LongRunningWorkflow",
            new object[] { new LongRunningWorkflowState(0, Array.Empty<string>()) },
            new(id: $"upgrade-on-continue-as-new_{Guid.NewGuid()}", taskQueue: TaskQueue));
        Console.WriteLine($"Started workflow: {handle.Id}");

        // Send the first item and wait until build 1.0 has processed it
        await handle.SignalAsync("Submit", FirstItem);
        while (await handle.QueryAsync<int>("ProcessedCount", Array.Empty<object>()) == 0)
        {
            await Task.Delay(500);
        }

        // A request without a run ID describes the latest run of the workflow
        var describeRequest = new DescribeWorkflowExecutionRequest
        {
            Namespace = client.Options.Namespace,
            Execution = new() { WorkflowId = handle.Id },
        };
        var info = (await client.WorkflowService.DescribeWorkflowExecutionAsync(describeRequest)).WorkflowExecutionInfo;
        Console.WriteLine($"Run {info.Execution.RunId} is on build {info.VersioningInfo?.DeploymentVersion?.BuildId}");

        // Now wait for the v2 worker to appear and become current. The workflow is idle, so it
        // does not see the new build and stays on 1.0.
        var workerV2Version = new WorkerDeploymentVersion(DeploymentName, "2.0");
        Console.WriteLine("Waiting for v2 worker to appear. Run `dotnet run worker-v2` in another terminal");
        await WaitForWorkerVersionAsync(client, workerV2Version);
        await SetCurrentVersionAsync(client, workerV2Version);

        // Find the old builds by their status. A build is Draining when it is no longer current
        // and still has open pinned workflows.
        var deployment = await client.WorkflowService.DescribeWorkerDeploymentAsync(new()
        {
            Namespace = client.Options.Namespace,
            DeploymentName = DeploymentName,
        });
        var oldBuilds = deployment.WorkerDeploymentInfo.VersionSummaries
            .Where(v => v.Status == WorkerDeploymentVersionStatus.Draining)
            .Select(v => $"'{DeploymentName}:{v.DeploymentVersion.BuildId}'");

        // The workflow is idle, so nothing else wakes it. Send one batch wake-up signal to the
        // workflows on the old builds. The README says when a real deployment should do this.
        var oldBuildQuery =
            $"TemporalWorkerDeploymentVersion IN ({string.Join(", ", oldBuilds)}) AND ExecutionStatus = 'Running'";

        // The workflow list can lag, so wait until it shows the workflow
        while ((await client.CountWorkflowsAsync(oldBuildQuery)).Count == 0)
        {
            await Task.Delay(500);
        }
        await client.WorkflowService.StartBatchOperationAsync(new()
        {
            Namespace = client.Options.Namespace,
            JobId = Guid.NewGuid().ToString(),
            VisibilityQuery = oldBuildQuery,
            Reason = "Wake up workflows on the old build",
            SignalOperation = new() { Signal = "WakeUp", Identity = "upgrade-on-continue-as-new-demo" },
        });
        Console.WriteLine("Sent the wake-up signal to workflows on Draining builds");

        // The run on 1.0 continues as new, and the next run starts on 2.0
        do
        {
            await Task.Delay(500);
            info = (await client.WorkflowService.DescribeWorkflowExecutionAsync(describeRequest)).WorkflowExecutionInfo;
        }
        while (info.VersioningInfo?.DeploymentVersion?.BuildId != "2.0");
        Console.WriteLine($"Run {info.Execution.RunId} is on build 2.0");

        // Build 2.0 processes the second item. The count from the first run was carried over.
        await handle.SignalAsync("Submit", SecondItem);
        await handle.SignalAsync("Finish", Array.Empty<object>());
        var processedCount = await handle.GetResultAsync<int>();
        Console.WriteLine($"Workflow completed: {processedCount} items processed");
        return processedCount;
    }

    private static async Task<TemporalClient> ConnectClientAsync()
    {
        var connectOptions = ClientEnvConfig.LoadClientConnectOptions();
        connectOptions.TargetHost ??= "localhost:7233";
        return await TemporalClient.ConnectAsync(connectOptions);
    }

    private static async Task RunWorkerV1Async(ParseResult parseResult, CancellationToken cancellationToken)
    {
        var client = await ConnectClientAsync();
        await WorkerV1.RunAsync(client, cancellationToken);
    }

    private static async Task RunWorkerV2Async(ParseResult parseResult, CancellationToken cancellationToken)
    {
        var client = await ConnectClientAsync();
        await WorkerV2.RunAsync(client, cancellationToken);
    }

    private static async Task RunDemoCommandAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        var client = await ConnectClientAsync();
        await RunDemoAsync(client);
    }

    private static async Task WaitForWorkerVersionAsync(TemporalClient client, WorkerDeploymentVersion version)
    {
        while (true)
        {
            try
            {
                var response = await client.WorkflowService.DescribeWorkerDeploymentAsync(new()
                {
                    Namespace = client.Options.Namespace,
                    DeploymentName = version.DeploymentName,
                });

                if (response.WorkerDeploymentInfo.VersionSummaries.Any(
                    v => v.DeploymentVersion?.BuildId == version.BuildId))
                {
                    return;
                }
            }
            catch (Temporalio.Exceptions.RpcException)
            {
                // Deployment not found yet
            }

            await Task.Delay(1000);
        }
    }

    private static async Task SetCurrentVersionAsync(TemporalClient client, WorkerDeploymentVersion version)
    {
        // First get the current deployment info for the conflict token
        var describeRequest = new DescribeWorkerDeploymentRequest
        {
            Namespace = client.Options.Namespace,
            DeploymentName = version.DeploymentName,
        };
        var describeResponse = await client.WorkflowService.DescribeWorkerDeploymentAsync(describeRequest);

        await client.WorkflowService.SetWorkerDeploymentCurrentVersionAsync(new()
        {
            Namespace = client.Options.Namespace,
            DeploymentName = version.DeploymentName,
            BuildId = version.BuildId,
            ConflictToken = describeResponse.ConflictToken,
        });

        // The change takes a moment to reach the task queues. A workflow sees the new build
        // only after that.
        do
        {
            await Task.Delay(500);
            describeResponse = await client.WorkflowService.DescribeWorkerDeploymentAsync(describeRequest);
        }
        while (describeResponse.WorkerDeploymentInfo.RoutingConfigUpdateState == RoutingConfigUpdateState.InProgress);
    }
}
