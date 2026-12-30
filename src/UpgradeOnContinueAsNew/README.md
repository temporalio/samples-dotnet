## Upgrade on Continue-as-New

> [!NOTE]
> Upgrade on Continue-as-New is in [Public Preview](https://docs.temporal.io/evaluate/development-production-features/release-stages#public-preview).
> The .NET API for it is experimental and may change.

This sample shows how a long-running pinned workflow moves to a new Worker Deployment Version when it continues as new.

A pinned workflow run stays on the build it started on, so its code can change without patching. A long-running workflow would keep its first build alive for as long as it runs. Continue-as-new solves this: the next run starts with an empty history, so it can start on the new build.

The sample creates two worker versions (1.0 and 2.0) within one deployment and demonstrates:
- **Detecting a new build**: The workflow checks `Workflow.TargetWorkerDeploymentVersionChanged`
- **Upgrading**: The workflow continues as new with `InitialVersioningBehavior.AutoUpgrade`, and the next run is pinned to the new build
- **Carrying state over**: The number of processed items and the items still waiting go to the next run as its input
- **Waking up idle workflows**: The demo sends one batch signal to the workflows on builds in Draining status. See [When to send the wake-up signal](#when-to-send-the-wake-up-signal)
- **An incompatible change without patching**: Version 2.0 adds an activity that version 1.0 does not have

### Steps to run this sample:

1) Run a [Temporal service](https://github.com/temporalio/samples-dotnet/tree/main/#how-to-use).
   Ensure that you're using at least Server version 1.30.2.

2) Start the main application (this will guide you through the sample):
```bash
dotnet run demo
```

3) Follow the prompts to start workers in separate terminals:
   - When prompted, run: `dotnet run worker-v1`
   - When prompted, run: `dotnet run worker-v2`

The sample will show the first run on build 1.0, the next run on build 2.0, and a final count of two processed items. Each worker terminal prints the item that its build processed.

### When to send the wake-up signal

Most workflows do not need it. Any signal, timer or activity result starts a workflow task. The workflow then sees the new build and moves on its own.

The wake-up signal is only for idle workflows. An idle workflow stays on its old build until something wakes it. That has two effects:

- The old build stays in Draining status while it has open pinned workflows, so its workers must keep running.
- A Worker Deployment has a [limit on the number of builds](https://docs.temporal.io/production-deployment/worker-deployments/worker-versioning/sunset-and-gc#garbage-collection), 100 on Temporal Cloud. Temporal only deletes builds that are Drained. When no build can be deleted, the workers of a new build cannot poll.

The signal has a cost. Each workflow it wakes gets one signal and one continue-as-new. On Temporal Cloud both are billable Actions.

So do not send it to every old build after every deployment. Send it when old builds have to close, for example:

- Old builds pile up and get close to the limit. A deploy step can leave the newest few old builds alone and wake only the older ones.
- You want to shut down the workers of an old build.
- A fix has to reach every workflow soon.

The demo sends the signal right after build 2.0 becomes current, because its workflow is idle and nothing else would wake it.

### Sending the wake-up signal from the command line

The demo sends the wake-up signal from code. The Temporal CLI can send the same batch signal:

```bash
temporal workflow signal \
    --name WakeUp \
    --query "TemporalWorkerDeploymentVersion = 'upgrade-on-continue-as-new:1.0' AND ExecutionStatus = 'Running'" \
    --reason "Wake up workflows on the old build"
```
