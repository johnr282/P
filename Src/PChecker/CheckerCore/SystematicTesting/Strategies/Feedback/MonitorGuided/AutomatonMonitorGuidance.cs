using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using PChecker.Runtime.Events;
using PChecker.Runtime.Values;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution.Solver;
using Plang.Compiler.TypeChecker.Types;
using BinOpType = Plang.Compiler.TypeChecker.AST.Expressions.BinOpType;
using UnaryOpType = Plang.Compiler.TypeChecker.AST.Expressions.UnaryOpType;

namespace PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided;

/// <summary>
/// A deterministic graph over handled monitor events. Outgoing guards for the same event must be disjoint.
/// Each transition evaluates its guard and destination arguments in the source location's parameter scope.
/// </summary>
internal sealed class AutomatonMonitorGuidance : IMonitorGuidance
{
    internal sealed class Location
    {
        internal bool IsTarget { get; }
        internal ImmutableArray<SymbolExpr> Parameters { get; }

        internal Location(bool isTarget = false, params SymbolExpr[] parameters)
        {
            IsTarget = isTarget;
            Parameters = parameters.ToImmutableArray();
        }
    }

    internal sealed class Transition
    {
        internal Location From { get; }
        internal Location To { get; }
        internal SymEvent Input { get; }
        internal SymExpr Guard { get; }
        internal ImmutableArray<SymExpr> Arguments { get; }

        internal Transition(Location from, Location to, SymEvent input, SymExpr guard, params SymExpr[] arguments)
        {
            if (!guard.Type.IsSameTypeAs(PrimitiveType.Bool) || arguments.Length != to.Parameters.Length ||
                arguments.Where((arg, i) => !to.Parameters[i].Type.IsAssignableFrom(arg.Type)).Any())
                throw new ArgumentException("Invalid transition guard or destination arguments.");

            From = from;
            To = to;
            Input = input;
            Guard = guard;
            Arguments = arguments.ToImmutableArray();
        }
    }

    private readonly Location _start;
    private readonly ILookup<Location, Transition> _outgoing;
    private readonly Dictionary<Location, int> _distance = new();

    internal AutomatonMonitorGuidance(Location start, params Transition[] transitions)
    {
        if (!start.Parameters.IsEmpty)
            throw new ArgumentException("The initial location must have no parameters.", nameof(start));
        _start = start;
        _outgoing = transitions.ToLookup(edge => edge.From);
        InitializeDistances(transitions);
    }

    private void InitializeDistances(Transition[] transitions)
    {
        var incoming = transitions.ToLookup(edge => edge.To);
        var targets = transitions.Select(edge => edge.To).Append(_start).Where(state => state.IsTarget).Distinct();
        var queue = new Queue<Location>(targets);
        foreach (var target in queue)
            _distance.Add(target, 0);
        while (queue.TryDequeue(out var state))
        {
            foreach (var edge in incoming[state])
                if (_distance.TryAdd(edge.From, _distance[state] + 1))
                    queue.Enqueue(edge.From);
        }
    }

    public IMonitorGuidanceRun StartRun(ISolver solver) => new Run(this);

    private GuidancePosition Position(Location state)
    {
        if (state.IsTarget)
            return new GuidancePosition.TargetReached();
        return _distance.TryGetValue(state, out int remaining)
            ? new GuidancePosition.Tracking(remaining) : new GuidancePosition.NoMatch();
    }

    private sealed class Run : IMonitorGuidanceRun
    {
        private readonly AutomatonMonitorGuidance _graph;
        private Location _state;
        private Dictionary<SymbolID, IPValue> _registers = new();
        public GuidancePosition Current { get; private set; }

        internal Run(AutomatonMonitorGuidance graph)
        {
            _graph = graph;
            _state = graph._start;
            Current = graph.Position(_state);
        }

        public GuidancePosition Observe(Event observedEvent)
        {
            if (Current is not GuidancePosition.Tracking)
                return Current;

            foreach (var edge in _graph._outgoing[_state])
            {
                if (!MonitorAnalyzer.EventTypeMatches(edge.Input.Event, observedEvent))
                    continue;
                var bindings = new Dictionary<SymbolID, IPValue>(_registers);
                BindPayload(edge.Input.Payload, observedEvent.Payload, bindings);
                if (!(PBool)Evaluate(edge.Guard, bindings))
                    continue;

                var next = new Dictionary<SymbolID, IPValue>();
                for (int i = 0; i < edge.Arguments.Length; i++)
                    next.Add(edge.To.Parameters[i].ID, Evaluate(edge.Arguments[i], bindings));
                _registers = next;
                _state = edge.To;
                return Current = _graph.Position(_state);
            }
            return Current = new GuidancePosition.NoMatch();
        }
    }

    private static void BindPayload(SymExpr pattern, IPValue value, Dictionary<SymbolID, IPValue> bindings)
    {
        switch (pattern)
        {
            case SymbolExpr symbol:
                bindings.Add(symbol.ID, value?.Clone());
                break;
            case NamedTupleExpr tuple:
                foreach (var (name, field) in tuple.Fields)
                    BindPayload(field, ((PNamedTuple)value)[name], bindings);
                break;
            case TupleExpr tuple:
                for (int i = 0; i < tuple.Fields.Length; i++)
                    BindPayload(tuple.Fields[i], ((PTuple)value)[i], bindings);
                break;
            case ConcreteExpr { Value: null } when value is null:
                break;
            default:
                throw new ArgumentException($"Invalid automaton payload pattern {pattern}.");
        }
    }

    private static IPValue Evaluate(SymExpr expression, Dictionary<SymbolID, IPValue> bindings)
    {
        IPValue Value(SymExpr expr) => Evaluate(expr, bindings);
        switch (expression)
        {
            case ConcreteExpr constant:
                return constant.Value;
            case SymbolExpr symbol:
                return bindings[symbol.ID];
            case BinaryExpr { Op: BinOpType.Eq } eq:
                return (PBool)EqualityComparer<IPValue>.Default.Equals(Value(eq.Left), Value(eq.Right));
            case BinaryExpr { Op: BinOpType.And } andExpr:
                return (PBool)Value(andExpr.Left) && (PBool)Value(andExpr.Right);
            case UnaryExpr { Op: UnaryOpType.Not } negation:
                return !(PBool)Value(negation.SubExpr);
            case CollectionContainsExpr contains:
                return Value(contains.Collection) switch
                {
                    PSet items => (PBool)items.Contains(Value(contains.Item)),
                    PMap map => (PBool)map.ContainsKey(Value(contains.Item)),
                    _ => throw new NotSupportedException($"Unsupported automaton membership expression {contains}.")
                };
            case CollectionAccessExpr access when Value(access.Collection) is PMap map:
                return map[Value(access.Index)];
            case CollectionInsertExpr insert when Value(insert.Collection) is PMap source:
                var extended = (PMap)source.Clone();
                extended.Add(Value(insert.Index), Value(insert.Value));
                return extended;
            case SetAddExpr add:
                var set = (PSet)Value(add.Set);
                var item = Value(add.Value);
                if (set.Contains(item))
                    return set;
                var updated = (PSet)set.Clone();
                updated.Add(item);
                return updated;
            default:
                throw new NotSupportedException($"Unsupported automaton expression {expression}.");
        }
    }
}
