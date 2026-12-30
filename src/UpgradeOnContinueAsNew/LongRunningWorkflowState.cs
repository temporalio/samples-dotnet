namespace TemporalioSamples.UpgradeOnContinueAsNew;

/// <summary>
/// The data one run hands to the next run when it continues as new. It is small on purpose,
/// because every run stores it in its history.
/// </summary>
public record LongRunningWorkflowState(int ProcessedCount, IReadOnlyList<string> Pending);
