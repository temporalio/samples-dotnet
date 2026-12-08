using System.CommandLine;
using Microsoft.Extensions.Logging;
using Temporalio.Client;
using Temporalio.Common.EnvConfig;
using Temporalio.Nexus;
using Temporalio.Nexus.Notifications;
using Temporalio.Worker;
using TemporalioSamples.NexusCompletionCallbacks;
using TemporalioSamples.NexusCompletionCallbacks.Caller;
using TemporalioSamples.NexusCompletionCallbacks.Handler;

const string endpointName = "nexus-completion-callbacks-endpoint";
const string handlerTaskQueue = "nexus-handler-task-queue";
const string completionTaskQueue = "nexus-completion-handler-task-queue";

using var loggerFactory = LoggerFactory.Create(builder =>
    builder.
        AddSimpleConsole(options => options.TimestampFormat = "[HH:mm:ss] ").
        SetMinimumLevel(LogLevel.Information));
var logger = loggerFactory.CreateLogger<Program>();

Task<TemporalClient> ConnectClientAsync()
{
    var connectOptions = ClientEnvConfig.LoadClientConnectOptions();
    connectOptions.TargetHost ??= "localhost:7233";
    connectOptions.LoggerFactory = loggerFactory;
    return TemporalClient.ConnectAsync(connectOptions);
}

async Task RunWorkerAsync(TemporalWorkerOptions options, CancellationToken cancellationToken)
{
    logger.LogInformation("Running worker on task queue {TaskQueue}", options.TaskQueue);
    using var worker = new TemporalWorker(await ConnectClientAsync(), options);
    try
    {
        await worker.ExecuteAsync(cancellationToken);
    }
    catch (OperationCanceledException)
    {
        logger.LogInformation("Worker cancelled");
    }
}

// Runs in the handler namespace. Hosts the Greet operation and the Activity backing it.
Task RunHandlerWorkerAsync(ParseResult parseResult, CancellationToken cancellationToken) =>
    RunWorkerAsync(
        new TemporalWorkerOptions(handlerTaskQueue).
            AddNexusService(new GreetingService()).
            AddActivity(GreetingActivities.CreateGreetingAsync),
        cancellationToken);

// Runs in the caller namespace. Hosts the on-complete operation and the Workflow it starts.
Task RunCompletionWorkerAsync(ParseResult parseResult, CancellationToken cancellationToken) =>
    RunWorkerAsync(
        new TemporalWorkerOptions(completionTaskQueue).
            AddNexusService(new GreetingCompletionService()).
            AddWorkflow<RecordCompletionWorkflow>(),
        cancellationToken);

// Runs in the caller namespace. Starts the Greet operation with a completion callback and exits
// without waiting for the result.
async Task RunStarterAsync(ParseResult parseResult, CancellationToken cancellationToken)
{
    var client = await ConnectClientAsync();
    var operationId = $"greeting-{Guid.NewGuid()}";
    await client.CreateNexusClient<IGreetingService>(endpointName).StartNexusOperationAsync(
        svc => svc.Greet(new("World")),
        new NexusOperationOptions<IGreetingService.GreetingOutput>(operationId)
        {
            ScheduleToCloseTimeout = TimeSpan.FromSeconds(10),
            CompletionCallbacks = new CompletionCallbackCollection<IGreetingService.GreetingOutput>.Builder
            {
                {
                    (IGreetingCompletionService svc, OnCompleteRequest<IGreetingService.GreetingOutput, IGreetingCompletionService.CallbackContext> req) =>
                        svc.OnComplete(req),
                    completionTaskQueue,
                    new IGreetingCompletionService.CallbackContext(operationId)
                },
            }.Build(),
        });
    // Temporal delivers the result to the completion worker when the operation finishes.
    logger.LogInformation("Started operation {OperationId}", operationId);
}

// Cancellation token passed to actions is cancelled on ctrl+c
var handlerWorkerCommand = new Command("handler-worker", "Run handler worker");
handlerWorkerCommand.SetAction(RunHandlerWorkerAsync);

var completionWorkerCommand = new Command("completion-worker", "Run completion worker");
completionWorkerCommand.SetAction(RunCompletionWorkerAsync);

var starterCommand = new Command("starter", "Run starter");
starterCommand.SetAction(RunStarterAsync);

var rootCommand = new RootCommand("Nexus completion callbacks sample")
{
    handlerWorkerCommand,
    completionWorkerCommand,
    starterCommand,
};
return await rootCommand.Parse(args).InvokeAsync();
