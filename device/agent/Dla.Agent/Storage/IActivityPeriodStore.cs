using Dla.Agent.Activity.Model;

namespace Dla.Agent.Storage;

/// <summary>
/// Abstraction for persisting and querying Contract 4 <see cref="ActivityPeriod"/> records.
/// </summary>
public interface IActivityPeriodStore
{
    int AppendActivityPeriods(IReadOnlyList<ActivityPeriod> periods);
    IReadOnlyList<ActivityPeriod> ReadActivityPeriods(DateTimeOffset? from = null, DateTimeOffset? to = null);
}
