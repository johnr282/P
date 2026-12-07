using PChecker.Runtime.Events;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution.Solver;

namespace PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided;

/// <summary>A reusable guidance definition. Each execution gets an independent cursor.</summary>
internal interface IMonitorGuidance
{
    IMonitorGuidanceRun StartRun(ISolver solver);
}

internal interface IMonitorGuidanceRun
{
    GuidancePosition Current { get; }

    /// <summary>Consumes one handled monitor event and returns the updated position.</summary>
    GuidancePosition Observe(Event observedEvent);
}

internal abstract record GuidancePosition
{
    /// <summary>Estimated remaining handled events. The estimate can increase or decrease.</summary>
    internal sealed record Tracking(int RemainingEvents) : GuidancePosition;

    /// <summary>The execution reached the guidance target.</summary>
    internal sealed record TargetReached : GuidancePosition;

    /// <summary>The guidance has no continuation for this execution prefix.</summary>
    internal sealed record NoMatch : GuidancePosition;
}
