using System.Collections.Generic;
using System.Collections.Immutable;
using PChecker.Runtime.Events;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution.Solver;

namespace PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided;

internal sealed class SequenceMonitorGuidance : IMonitorGuidance
{
    private readonly ImmutableArray<SymEvent> _events;
    private readonly SymExpr _violationCondition;

    internal SequenceMonitorGuidance(IEnumerable<SymEvent> events, SymExpr violationCondition)
    {
        _events = events.ToImmutableArray();
        _violationCondition = violationCondition;
    }

    public IMonitorGuidanceRun StartRun(ISolver solver) => new Run(_events, _violationCondition, solver);

    private sealed class Run : IMonitorGuidanceRun
    {
        private readonly ImmutableArray<SymEvent> _events;
        private readonly ISolver _solver;
        private SymExpr _condition;

        public GuidancePosition Current { get; private set; }

        internal Run(ImmutableArray<SymEvent> events, SymExpr condition, ISolver solver)
        {
            _events = events;
            _condition = condition;
            _solver = solver;
            Current = PositionAtDistance(events.Length);
        }

        public GuidancePosition Observe(Event observedEvent)
        {
            if (Current is not GuidancePosition.Tracking tracking)
                return Current;

            var expected = _events[_events.Length - tracking.RemainingEvents];
            if (MonitorAnalyzer.EventTypeMatches(expected.Event, observedEvent))
            {
                var payload = new ConcreteExpr(observedEvent.Payload?.Clone(), expected.Payload.Type);
                var candidate = SymExprFactory.And(_condition, SymExprFactory.Equal(expected.Payload, payload));
                if (_solver.CheckSat(candidate) == SatResult.Sat)
                {
                    _condition = candidate;
                    Current = PositionAtDistance(tracking.RemainingEvents - 1);
                    return Current;
                }
            }

            Current = new GuidancePosition.NoMatch();
            return Current;
        }

        private static GuidancePosition PositionAtDistance(int remaining) => remaining == 0
            ? new GuidancePosition.TargetReached()
            : new GuidancePosition.Tracking(remaining);
    }
}
