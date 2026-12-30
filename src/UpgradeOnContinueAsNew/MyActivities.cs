using Temporalio.Activities;

namespace TemporalioSamples.UpgradeOnContinueAsNew;

public class MyActivities
{
    [Activity]
    public void ProcessItem(string item) => Console.WriteLine($"Processed {item}");

    [Activity]
    public string CheckItem(string item) => item.Trim();
}
