# Completion callbacks for standalone Nexus operations

This sample shows how to attach a completion callback when starting a standalone Nexus operation.
When the operation finishes, Temporal calls an on-complete Nexus operation on a Worker you choose,
passing the operation's result or failure and a source context value you supplied at start time.
The starter exits right after starting the operation; the result arrives later at a separate
completion Worker.

The APIs used by this sample are experimental and may be subject to breaking changes.

### Sample structure

| File | Purpose                                                                               |
|---|---------------------------------------------------------------------------------------|
| [`IGreetingService.cs`](IGreetingService.cs) | Nexus service the caller starts an operation on                                       |
| [`IGreetingCompletionService.cs`](IGreetingCompletionService.cs) | Nexus service with the on-complete operation that receives the callback               |
| [`Handler/GreetingService.cs`](Handler/GreetingService.cs) | Greet operation, backed by a Standalone Activity (handler namespace)                  |
| [`Handler/GreetingActivities.cs`](Handler/GreetingActivities.cs) | The Activity backing the Greet operation                                              |
| [`Caller/GreetingCompletionService.cs`](Caller/GreetingCompletionService.cs) | On-complete operation that starts a Workflow to record the outcome (caller namespace) |
| [`Caller/RecordCompletionWorkflow.cs`](Caller/RecordCompletionWorkflow.cs) | Workflow that logs each callback's outcome                                            |
| [`Program.cs`](Program.cs) | Handler Worker, completion Worker, and the starter that attaches the callback         |

## Run locally

Nexus completion callbacks currently require a pre-release Temporal CLI build. Download
[Temporal CLI `v1.10.5-nexus-handler-callbacks`](https://github.com/temporalio/cli/releases/tag/v1.10.5-nexus-handler-callbacks),
extract it, and put the `temporal` executable in this directory. The commands below run it as
`./temporal`, so it doesn't conflict with any `temporal` CLI you already have installed.

The server and both Workers keep running, so run each step in its own terminal from this directory.

1. Start the server with caller and handler namespaces:

   ```bash
   ./temporal server start-dev \
     --dynamic-config-value activity.enableCallbacks=true \
     --namespace nexus-completion-callbacks-caller \
     --namespace nexus-completion-callbacks-handler
   ```

2. Create an endpoint targeting the handler namespace and task queue:

   ```bash
   ./temporal operator nexus endpoint create \
     --name nexus-completion-callbacks-endpoint \
     --target-namespace nexus-completion-callbacks-handler \
     --target-task-queue nexus-handler-task-queue
   ```

3. Start the handler Worker:

   ```bash
   TEMPORAL_NAMESPACE=nexus-completion-callbacks-handler dotnet run handler-worker
   ```

4. Start the completion Worker in the caller namespace:

   ```bash
   TEMPORAL_NAMESPACE=nexus-completion-callbacks-caller dotnet run completion-worker
   ```

5. Start the operation from the caller namespace:

   ```bash
   TEMPORAL_NAMESPACE=nexus-completion-callbacks-caller dotnet run starter
   ```

The starter logs the operation ID and exits:

```text
[18:18:50] info: Program[0]
      Started operation greeting-<uuid>
```

When the operation finishes, Temporal delivers the result to the completion Worker by calling its
on-complete operation. The on-complete operation starts a `RecordCompletionWorkflow`, which logs the
result. Switch to the completion Worker's terminal from step 4 to see it:

```text
[18:18:50] info: Temporalio.Workflow:RecordCompletionWorkflow[0]
      Operation greeting-<uuid> succeeded: Hello, World!
```
