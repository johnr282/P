using System.Linq;
using NUnit.Framework;
using PChecker.Runtime.Values;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution;
using Plang.Compiler;
using Plang.Compiler.TypeChecker.AST.Declarations;
using Plang.Compiler.TypeChecker.AST.States;
using Plang.Compiler.TypeChecker.Types;
using RuntimeEvent = PChecker.Runtime.Events.Event;
using static PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.AutomatonMonitorGuidance;
using static PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.GuidancePosition;
using static PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution.SymExprFactory;

namespace UnitTests;

[TestFixture]
public class AutomatonMonitorGuidanceTests
{
    [TestCase(true, typeof(TargetReached))]
    [TestCase(false, typeof(NoMatch))]
    public void SingleLocationWithoutEdgesIsTerminal(bool isTarget, System.Type expected)
    {
        var run = new AutomatonMonitorGuidance(new Location(isTarget)).StartRun(null);

        Assert.That(run.Current, Is.TypeOf(expected));
        Assert.That(run.Observe(new eHold(1)), Is.TypeOf(expected));
    }

    [Test]
    public void DistanceUsesTheNearestTargetAndCanIncreaseOnADetour()
    {
        var start = new Location();
        var detour = new Location();
        var last = new Location();
        var nearTarget = new Location(isTarget: true);
        var farTarget = new Location(isTarget: true);
        var hold = NodeInput(nameof(eHold));
        var release = NodeInput(nameof(eRelease));
        var graph = new AutomatonMonitorGuidance(start,
            new Transition(start, detour, hold, True),
            new Transition(detour, last, hold, True),
            new Transition(last, farTarget, hold, True),
            new Transition(start, nearTarget, release, True));

        var run = graph.StartRun(null);
        Assert.That(run.Current, Is.EqualTo(new Tracking(1)));
        Assert.That(run.Observe(new eHold(1)), Is.EqualTo(new Tracking(2)));
        Assert.That(run.Observe(new eHold(1)), Is.EqualTo(new Tracking(1)));
        Assert.That(run.Observe(new eHold(1)), Is.TypeOf<TargetReached>());
        Assert.That(graph.StartRun(null).Observe(new eRelease(1)), Is.TypeOf<TargetReached>());
    }

    [Test]
    public void EnteringACycleWithNoPathToATargetEndsTracking()
    {
        var start = new Location();
        var trap = new Location();
        var hold = NodeInput(nameof(eHold));
        var release = NodeInput(nameof(eRelease));
        var graph = new AutomatonMonitorGuidance(start,
            new Transition(start, new Location(isTarget: true), release, True),
            new Transition(start, trap, hold, True),
            new Transition(trap, trap, hold, True));

        var run = graph.StartRun(null);
        Assert.That(run.Current, Is.EqualTo(new Tracking(1)));
        Assert.That(run.Observe(new eHold(1)), Is.TypeOf<NoMatch>());
        Assert.That(run.Observe(new eRelease(1)), Is.TypeOf<NoMatch>());
    }

    private static SymEvent NodeInput(string name)
    {
        var input = Input(name, IntField("node"));
        return new SymEvent(input, new SymbolFactory().CreateFresh(input.PayloadType));
    }

    [Test]
    public void SelfLoopCanSwapStateParametersUsingTheirValuesBeforeTheTransition()
    {
        var symbols = new SymbolFactory();
        var x = (SymbolExpr)symbols.CreateFresh(PrimitiveType.Int);
        var y = (SymbolExpr)symbols.CreateFresh(PrimitiveType.Int);
        var zero = new ConcreteExpr(new PInt(0), PrimitiveType.Int);
        var hold = Input(nameof(eHold), IntField("node"));
        var payload = (NamedTupleExpr)symbols.CreateFresh(hold.PayloadType);
        var input = new SymEvent(hold, payload);
        var node = payload.Fields["node"];
        var start = new Location();
        var pair = new Location(false, x, y);
        var target = new Location(isTarget: true);
        var graph = new AutomatonMonitorGuidance(start,
            new Transition(start, pair, input, True, node, zero),
            new Transition(pair, pair, input, Equal(node, x), y, x),
            new Transition(pair, target, input, And(Not(Equal(node, x)), Equal(node, y))));
        var run = graph.StartRun(null);

        Assert.That(run.Observe(new eHold(7)), Is.EqualTo(new Tracking(1)));
        Assert.That(run.Observe(new eHold(7)), Is.EqualTo(new Tracking(1)));
        Assert.That(run.Observe(new eHold(7)), Is.TypeOf<TargetReached>());
    }

    [Test]
    public void MutexReleasesAndReacquiresBeforeAConflictingHold()
    {
        var hold = Input(nameof(eHold), IntField("node"));
        var release = Input(nameof(eRelease), IntField("node"));
        var analyzer = Monitor("Mutex", "heldBy",
            StateWith("WaitForHold", hold), StateWith("WaitForRelease", hold, release));
        var run = analyzer.GetMutexAutomatonGuidance().StartRun(null);

        Assert.That(run.Current, Is.EqualTo(new Tracking(2)));
        foreach (var owner in new[] { 11, 22, 33 })
        {
            Assert.That(run.Observe(new eHold(owner)), Is.EqualTo(new Tracking(1)));
            Assert.That(run.Observe(new eRelease(99)), Is.EqualTo(new Tracking(1)));
            Assert.That(run.Observe(new eHold(owner)), Is.EqualTo(new Tracking(1)));
            Assert.That(run.Observe(new eRelease(owner)), Is.EqualTo(new Tracking(2)));
        }
        Assert.That(run.Observe(new eHold(44)), Is.EqualTo(new Tracking(1)));
        Assert.That(run.Observe(new eHold(33)), Is.TypeOf<TargetReached>());
        Assert.That(run.Observe(new eRelease(44)), Is.TypeOf<TargetReached>());
    }

    [Test]
    public void ConcurrentLeaderRunsRememberTheirOwnFirstLeader()
    {
        var chosen = Input(nameof(eLeaderChosen), IntField("leader"));
        var guidance = Monitor("OneLeaderPerElection", "chosenLeader",
            StateWith("NoLeaderChosen", chosen), StateWith("LeaderChosen", chosen)).GetLeaderAutomatonGuidance();
        var first = guidance.StartRun(null);
        var second = guidance.StartRun(null);

        Assert.That(first.Observe(new eLeaderChosen(7)), Is.EqualTo(new Tracking(1)));
        Assert.That(second.Current, Is.EqualTo(new Tracking(2)));
        Assert.That(second.Observe(new eLeaderChosen(8)), Is.EqualTo(new Tracking(1)));
        Assert.That(first.Observe(new eLeaderChosen(7)), Is.EqualTo(new Tracking(1)));
        Assert.That(second.Observe(new eLeaderChosen(7)), Is.TypeOf<TargetReached>());
        Assert.That(first.Observe(new eHold(8)), Is.TypeOf<NoMatch>());
        Assert.That(first.Observe(new eLeaderChosen(8)), Is.TypeOf<NoMatch>());
    }

    [TestCase(9, 10, typeof(TargetReached))]
    [TestCase(9, 9, typeof(Tracking))]
    [TestCase(9, -1, typeof(NoMatch))]
    [TestCase(-1, 9, typeof(NoMatch))]
    public void LearnedValueGuidanceTracksConflictsBetweenInitializedValues(int first, int next, System.Type expected)
    {
        var learn = Input(nameof(eLearn), IntField("v"));
        var run = Monitor("OneValueTaught", "decided", StateWith("Init", learn))
            .GetOneValueTaughtAutomatonGuidance().StartRun(null);

        run.Observe(new eLearn(first));
        Assert.That(run.Observe(new eLearn(next)), Is.TypeOf(expected));
    }

    [Test]
    public void AtomicityRemembersPreparedTransactionsAcrossInterleavedRepliesAndResetsOnANewRun()
    {
        var status = new Plang.Compiler.TypeChecker.AST.Declarations.PEnum("Status",
            new PParser.EnumTypeDefDeclContext(null, 0));
        const int success = 7;
        status.AddElement(new EnumElem("SUCCESS", new PParser.EnumElemContext(null, 0)) { Value = success });
        status.AddElement(new EnumElem("ERROR", new PParser.EnumElemContext(null, 0)) { Value = 0 });
        var init = Input(nameof(eMonitor_AtomicityInitialize), PrimitiveType.Int);
        var prepare = Input(nameof(ePrepareResp), IntField("transId"));
        var ack = Input(nameof(eDecisionAck), IntField("transId"));
        var write = Input(nameof(eWriteTransResp), new NamedTupleType([
            new NamedTupleEntry { Name = "transId", Type = PrimitiveType.Int },
            new NamedTupleEntry { Name = "status", Type = new EnumType(status) }
        ]));
        var guidance = Monitor("AtomicityInvariant", null, StateWith("Init", init),
            StateWith("WaitForEvents", prepare, ack, write)).GetAtomicityAutomatonGuidance();
        var run = guidance.StartRun(null);
        var waiting = new Tracking(1);

        Assert.That(run.Current, Is.EqualTo(new Tracking(2)));
        Assert.That(run.Observe(new eMonitor_AtomicityInitialize()), Is.EqualTo(waiting));
        Assert.That(run.Observe(new ePrepareResp(17)), Is.EqualTo(waiting));
        Assert.That(run.Observe(new ePrepareResp(23)), Is.EqualTo(waiting));
        Assert.That(run.Observe(new ePrepareResp(17)), Is.EqualTo(waiting));
        Assert.That(run.Observe(new eDecisionAck(42)), Is.EqualTo(waiting));
        Assert.That(run.Observe(new eWriteTransResp(17, success)), Is.EqualTo(waiting));
        Assert.That(run.Observe(new eWriteTransResp(23, success)), Is.EqualTo(waiting));
        Assert.That(run.Observe(new eWriteTransResp(42, 0)), Is.EqualTo(waiting));
        Assert.That(run.Observe(new eWriteTransResp(42, success)), Is.TypeOf<TargetReached>());

        var fresh = guidance.StartRun(null);
        fresh.Observe(new eMonitor_AtomicityInitialize());
        Assert.That(fresh.Observe(new eWriteTransResp(17, success)), Is.TypeOf<TargetReached>());
    }

    private static MonitorAnalyzer Monitor(string name, string field, params State[] states)
    {
        var machine = new Machine(name, new PParser.SpecMachineDeclContext(null, 0));
        var observes = new NamedEventSet(string.Empty, null);
        if (field != null)
            machine.AddField(new Variable(field) { Type = PrimitiveType.Int });
        states[0].IsStart = true;
        foreach (var state in states)
            machine.AddState(state);
        machine.StartState = states[0];
        foreach (var input in states.SelectMany(state => state.AllEventHandlers.Select(handler => handler.Key)).Distinct())
            observes.AddEvent(input);
        machine.Observes = observes;
        return new MonitorAnalyzer(machine);
    }

    private static State StateWith(string name, params Event[] events)
    {
        var state = new State(new PParser.StateDeclContext(null, 0), name);
        foreach (var input in events)
            state[input] = new EventDoAction(null, input, null);
        return state;
    }

    private static Event Input(string name, PLanguageType type) =>
        new(name, new PParser.EventDeclContext(null, 0)) { PayloadType = type };

    private static NamedTupleType IntField(string name) =>
        new([new NamedTupleEntry { Name = name, Type = PrimitiveType.Int }]);

    private sealed class eHold(int node) : RuntimeEvent(new PNamedTuple(["node"], new PInt(node)));
    private sealed class eRelease(int node) : RuntimeEvent(new PNamedTuple(["node"], new PInt(node)));
    private sealed class eLeaderChosen(int leader) : RuntimeEvent(new PNamedTuple(["leader"], new PInt(leader)));
    private sealed class eLearn(int value) : RuntimeEvent(new PNamedTuple(["v"], new PInt(value)));
    private sealed class eMonitor_AtomicityInitialize() : RuntimeEvent(new PInt(3));
    private sealed class ePrepareResp(int id) : RuntimeEvent(new PNamedTuple(["transId"], new PInt(id)));
    private sealed class eDecisionAck(int id) : RuntimeEvent(new PNamedTuple(["transId"], new PInt(id)));
    private sealed class eWriteTransResp(int id, int status) :
        RuntimeEvent(new PNamedTuple(["transId", "status"], new PInt(id), new PInt(status)));
}
