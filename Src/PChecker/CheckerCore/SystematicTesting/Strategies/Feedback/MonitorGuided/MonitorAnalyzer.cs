using PChecker.Runtime.Events;
using PChecker.Runtime.Exceptions;
using PChecker.Runtime.Values;
using PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution;
using Plang.Compiler.TypeChecker.AST.Declarations;
using Plang.Compiler.TypeChecker.AST.States;
using Plang.Compiler.TypeChecker.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using ASTEvent = Plang.Compiler.TypeChecker.AST.Declarations.Event;
using RuntimeEvent = PChecker.Runtime.Events.Event;
using Location = PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.AutomatonMonitorGuidance.Location;
using Transition = PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.AutomatonMonitorGuidance.Transition;
using static PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided.SymbolicExecution.SymExprFactory;

namespace PChecker.SystematicTesting.Strategies.Feedback.MonitorGuided
{
    internal class MonitorAnalyzer
    {
        private readonly Machine _monitorAST;

        internal MonitorAnalyzer(Machine monitorAST)
        {
            _monitorAST = monitorAST;
        }

        /// <summary>
        /// Guides OneLeaderPerElection from its start state to two different leaders.
        /// </summary>
        internal SequenceMonitorGuidance GetLeaderSequenceGuidance()
        {
            return CreateTwoEventGuidance(GetLeaderEvent(), "leader", "chosenLeader", "NoLeaderChosen", "LeaderChosen");
        }

        private (ASTEvent Event, MapType Leaders) GetSafetyOneLeaderInputs()
        {
            var observed = _monitorAST.Observes?.Events.ToArray();
            var start = _monitorAST.StartState;
            if (observed?.Length != 1 || observed[0].Name != "eBecomeLeader" ||
                start?.Name != "Init" || !HandlesEvent(start, observed[0]))
            {
                throw new PInternalException("SafetyOneLeader guidance requires Init to handle its only observed event, eBecomeLeader.");
            }

            var becomeLeader = observed[0];
            RequireIntegerPayloadField(becomeLeader, "term");
            if (becomeLeader.PayloadType.Canonicalize() is not NamedTupleType payload ||
                !payload.LookupEntry("leader", out var leader) ||
                !_monitorAST.LookupEntry("termToLeader", out var field) ||
                field.Type.Canonicalize() is not MapType leaders ||
                !leaders.KeyType.IsSameTypeAs(PrimitiveType.Int) || !leaders.ValueType.IsSameTypeAs(leader.Type))
            {
                throw new PInternalException("SafetyOneLeader guidance requires termToLeader to map integer terms to the eBecomeLeader leader type.");
            }
            return (becomeLeader, leaders);
        }

        internal SequenceMonitorGuidance GetSafetyOneLeaderSequenceGuidance()
        {
            var (becomeLeader, _) = GetSafetyOneLeaderInputs();
            var symbols = new SymbolFactory();
            var first = (NamedTupleExpr)symbols.CreateFresh(becomeLeader.PayloadType);
            var second = (NamedTupleExpr)symbols.CreateFresh(becomeLeader.PayloadType);
            var violation = And(Equal(first.Fields["term"], second.Fields["term"]),
                Not(Equal(first.Fields["leader"], second.Fields["leader"])));
            return new SequenceMonitorGuidance(new[]
            {
                new SymEvent(becomeLeader, first),
                new SymEvent(becomeLeader, second)
            }, violation);
        }

        internal AutomatonMonitorGuidance GetSafetyOneLeaderAutomatonGuidance()
        {
            var (becomeLeader, mapType) = GetSafetyOneLeaderInputs();
            var symbols = new SymbolFactory();
            var payload = (NamedTupleExpr)symbols.CreateFresh(becomeLeader.PayloadType);
            var input = new SymEvent(becomeLeader, payload);
            var term = payload.Fields["term"];
            var leader = payload.Fields["leader"];
            var leaders = (SymbolExpr)symbols.CreateFresh(mapType);
            var known = new CollectionContainsExpr(leaders, term);
            var same = Equal(new CollectionAccessExpr(leaders, term, mapType.ValueType), leader);
            var empty = new ConcreteExpr(new PMap(), mapType);
            var start = new Location();
            var tracking = new Location(false, leaders);
            var target = new Location(isTarget: true);
            return new AutomatonMonitorGuidance(start,
                new Transition(start, tracking, input, True, new CollectionInsertExpr(empty, term, leader)),
                new Transition(tracking, tracking, input, Not(known), new CollectionInsertExpr(leaders, term, leader)),
                new Transition(tracking, tracking, input, And(known, same), leaders),
                new Transition(tracking, target, input, And(known, Not(same))));
        }

        private ASTEvent GetLeaderEvent()
        {
            var observed = _monitorAST.Observes?.Events.ToArray();
            if (observed == null || observed.Length != 1 || observed[0].Name != "eLeaderChosen")
            {
                throw new PInternalException("Leader-election guidance requires the monitor to observe only eLeaderChosen.");
            }

            return observed[0];
        }

        /// <summary>
        /// Guides Mutex from its start state to holds by two different nodes with no intervening release.
        /// </summary>
        internal SequenceMonitorGuidance GetMutexSequenceGuidance()
        {
            var (hold, _) = GetMutexEvents();
            return CreateTwoEventGuidance(hold, "node", "heldBy", "WaitForHold", "WaitForRelease");
        }

        private (ASTEvent Hold, ASTEvent Release) GetMutexEvents()
        {
            var observed = _monitorAST.Observes?.Events.ToArray();
            var hold = observed?.SingleOrDefault(e => e.Name == "eHold");
            var release = observed?.SingleOrDefault(e => e.Name == "eRelease");
            if (observed?.Length != 2 || hold == null || release == null)
            {
                throw new PInternalException("Mutex guidance requires the monitor to observe only eHold and eRelease.");
            }

            RequireIntegerPayloadField(release, "node");
            return (hold, release);
        }

        /// <summary>
        /// Guides AtomicityInvariant toward a successful write response for a transaction with no prepare replies.
        /// </summary>
        internal SequenceMonitorGuidance GetAtomicitySequenceGuidance()
        {
            var (initialize, prepare, acknowledge, write) = GetAtomicityEvents();
            return CreateAtomicitySequence(initialize, prepare, acknowledge, write);
        }

        private (ASTEvent Initialize, ASTEvent Prepare, ASTEvent Acknowledge, ASTEvent Write) GetAtomicityEvents()
        {
            var observed = _monitorAST.Observes?.Events.ToArray();
            var initialize = observed?.SingleOrDefault(e => e.Name == "eMonitor_AtomicityInitialize");
            var prepare = observed?.SingleOrDefault(e => e.Name == "ePrepareResp");
            var acknowledge = observed?.SingleOrDefault(e => e.Name == "eDecisionAck");
            var write = observed?.SingleOrDefault(e => e.Name == "eWriteTransResp");
            var startState = _monitorAST.StartState;
            var waitState = _monitorAST.GetState("WaitForEvents");
            if (initialize?.PayloadType?.IsSameTypeAs(PrimitiveType.Int) != true || prepare == null ||
                acknowledge == null || write == null || startState?.Name != "Init" || waitState == null ||
                !HandlesEvent(startState, initialize) || !HandlesEvent(waitState, prepare) ||
                !HandlesEvent(waitState, acknowledge) || !HandlesEvent(waitState, write))
            {
                throw new PInternalException("Atomicity guidance requires integer initialization and handlers for " +
                    "prepare replies, decision acknowledgements, and write responses in WaitForEvents.");
            }

            RequireIntegerPayloadField(prepare, "transId");
            RequireIntegerPayloadField(acknowledge, "transId");
            RequireIntegerPayloadField(write, "transId");
            return (initialize, prepare, acknowledge, write);
        }

        private static SequenceMonitorGuidance CreateAtomicitySequence(ASTEvent initialize, ASTEvent prepare,
            ASTEvent acknowledge, ASTEvent write)
        {
            const int participantCount = 3;
            var symbols = new SymbolFactory();
            var initializePayload = symbols.CreateFresh(PrimitiveType.Int);
            var execution = new List<SymEvent>
            {
                new SymEvent(initialize, initializePayload)
            };
            SymExpr condition = SymExprFactory.Equal(initializePayload,
                new ConcreteExpr((PInt)participantCount, PrimitiveType.Int));

            NamedTupleExpr AddEvent(ASTEvent eventType)
            {
                var payload = (NamedTupleExpr)symbols.CreateFresh(eventType.PayloadType.Canonicalize());
                execution.Add(new SymEvent(eventType, payload));
                return payload;
            }

            void Require(SymExpr constraint)
            {
                condition = SymExprFactory.And(condition, constraint);
            }

            var committed = (NamedTupleExpr)symbols.CreateFresh(write.PayloadType.Canonicalize());
            var committedTransactionId = committed.Fields["transId"];
            void AddParticipantReplies(ASTEvent eventType, string resultField, string resultValue)
            {
                var expectedResult = RequireEnumPayloadValue(eventType, resultField, resultValue);
                var participants = new List<SymExpr>(participantCount);
                for (var i = 0; i < participantCount; i++)
                {
                    var reply = AddEvent(eventType);
                    Require(SymExprFactory.Equal(reply.Fields["transId"], committedTransactionId));
                    Require(SymExprFactory.Equal(reply.Fields[resultField], expectedResult));

                    var participant = reply.Fields["participant"];
                    foreach (var previous in participants)
                    {
                        Require(SymExprFactory.Not(SymExprFactory.Equal(participant, previous)));
                    }
                    participants.Add(participant);
                }
            }

            AddParticipantReplies(prepare, "status", "SUCCESS");
            AddParticipantReplies(acknowledge, "decision", "COMMIT");

            var success = RequireEnumPayloadValue(write, "status", "SUCCESS");
            execution.Add(new SymEvent(write, committed));
            Require(SymExprFactory.Equal(committed.Fields["status"], success));

            // A successful write can precede the benchmark's spurious success for another transaction.
            var unprepared = AddEvent(write);
            Require(SymExprFactory.Not(SymExprFactory.Equal(unprepared.Fields["transId"], committedTransactionId)));
            Require(SymExprFactory.Equal(unprepared.Fields["status"], success));

            return new SequenceMonitorGuidance(execution, condition);
        }

        /// <summary>
        /// Guides OneValueTaught from the first learned value to a conflicting value.
        /// </summary>
        internal SequenceMonitorGuidance GetOneValueTaughtSequenceGuidance()
        {
            return CreateTwoEventGuidance(GetLearnEvent(), "v", "decided", "Init", "Init",
                uninitializedValue: -1);
        }

        private ASTEvent GetLearnEvent()
        {
            var observed = _monitorAST.Observes?.Events.ToArray();
            if (observed == null || observed.Length != 1 || observed[0].Name != "eLearn")
            {
                throw new PInternalException("OneValueTaught guidance requires the monitor to observe only eLearn.");
            }

            return observed[0];
        }

        private void ValidateTwoEventMonitor(ASTEvent eventType, string payloadField, string monitorField,
            string startStateName, string nextStateName)
        {
            RequireIntegerPayloadField(eventType, payloadField);

            var startState = _monitorAST.StartState;
            var nextState = _monitorAST.GetState(nextStateName);
            if (startState?.Name != startStateName || nextState == null)
            {
                throw new PInternalException($"Guidance for '{_monitorAST.Name}' requires start state " +
                    $"'{startStateName}' and state '{nextStateName}'.");
            }

            if (!_monitorAST.LookupEntry(monitorField, out var field) || !field.Type.IsSameTypeAs(PrimitiveType.Int))
            {
                throw new PInternalException($"Guidance for '{_monitorAST.Name}' requires integer field '{monitorField}'.");
            }

            if (!HandlesEvent(startState, eventType) || !HandlesEvent(nextState, eventType))
            {
                throw new PInternalException($"Guidance for '{_monitorAST.Name}' requires '{eventType.Name}' handlers " +
                    $"in both '{startStateName}' and '{nextStateName}'.");
            }
        }

        private SequenceMonitorGuidance CreateTwoEventGuidance(ASTEvent eventType, string payloadField, string monitorField,
            string startStateName, string nextStateName, long? uninitializedValue = null)
        {
            ValidateTwoEventMonitor(eventType, payloadField, monitorField, startStateName, nextStateName);
            // The first handler overwrites the tracked field before the second handler reads it.
            var symbols = new SymbolFactory();
            var payloadType = eventType.PayloadType.Canonicalize();
            var firstPayload = (NamedTupleExpr)symbols.CreateFresh(payloadType);
            var secondPayload = (NamedTupleExpr)symbols.CreateFresh(payloadType);
            var firstValue = firstPayload.Fields[payloadField];
            var secondValue = secondPayload.Fields[payloadField];
            var condition = SymExprFactory.Not(SymExprFactory.Equal(firstValue, secondValue));
            if (uninitializedValue is long sentinel)
            {
                var unset = new ConcreteExpr((PInt)sentinel, PrimitiveType.Int);
                condition = SymExprFactory.And(condition, SymExprFactory.Not(SymExprFactory.Equal(firstValue, unset)));
                condition = SymExprFactory.And(condition, SymExprFactory.Not(SymExprFactory.Equal(secondValue, unset)));
            }

            return new SequenceMonitorGuidance(new[]
            {
                new SymEvent(eventType, firstPayload),
                new SymEvent(eventType, secondPayload)
            }, condition);
        }

        internal AutomatonMonitorGuidance GetLeaderAutomatonGuidance() =>
            CreateValueAutomaton(GetLeaderEvent(), "leader", "chosenLeader", "NoLeaderChosen", "LeaderChosen");

        internal AutomatonMonitorGuidance GetOneValueTaughtAutomatonGuidance() =>
            CreateValueAutomaton(GetLearnEvent(), "v", "decided", "Init", "Init", uninitializedValue: -1);

        internal AutomatonMonitorGuidance GetMutexAutomatonGuidance()
        {
            var (hold, release) = GetMutexEvents();
            return CreateValueAutomaton(hold, "node", "heldBy", "WaitForHold", "WaitForRelease", release);
        }

        private AutomatonMonitorGuidance CreateValueAutomaton(ASTEvent eventType, string payloadField,
            string monitorField, string startName, string nextName, ASTEvent release = null, long? uninitializedValue = null)
        {
            ValidateTwoEventMonitor(eventType, payloadField, monitorField, startName, nextName);
            var symbols = new SymbolFactory();
            var input = new SymEvent(eventType, symbols.CreateFresh(eventType.PayloadType));
            var value = ((NamedTupleExpr)input.Payload).Fields[payloadField];
            var remembered = (SymbolExpr)symbols.CreateFresh(PrimitiveType.Int);
            var start = new Location();
            var tracking = new Location(false, remembered);
            var target = new Location(isTarget: true);
            var same = Equal(value, remembered);
            var valid = uninitializedValue is long sentinel
                ? Not(Equal(value, new ConcreteExpr((PInt)sentinel, PrimitiveType.Int))) : True;
            var edges = new List<Transition>
            {
                new(start, tracking, input, valid, value),
                new(tracking, tracking, input, same, remembered),
                new(tracking, target, input, And(valid, Not(same)))
            };
            if (release != null)
            {
                if (!HandlesEvent(_monitorAST.GetState(nextName), release))
                    throw new PInternalException($"Mutex guidance requires a release handler in {nextName}.");
                var released = new SymEvent(release, symbols.CreateFresh(release.PayloadType));
                var byOwner = Equal(((NamedTupleExpr)released.Payload).Fields[payloadField], remembered);
                edges.Add(new Transition(tracking, start, released, byOwner));
                edges.Add(new Transition(tracking, tracking, released, Not(byOwner), remembered));
            }
            return new AutomatonMonitorGuidance(start, edges.ToArray());
        }

        internal AutomatonMonitorGuidance GetAtomicityAutomatonGuidance()
        {
            var (initialize, prepare, acknowledge, write) = GetAtomicityEvents();
            var symbols = new SymbolFactory();
            SymEvent Input(ASTEvent e) => new(e, symbols.CreateFresh(e.PayloadType));
            var setType = new SetType(PrimitiveType.Int);
            var prepared = (SymbolExpr)symbols.CreateFresh(setType);
            var start = new Location();
            var waiting = new Location(false, prepared);
            var target = new Location(isTarget: true);
            var reply = Input(prepare);
            var response = Input(write);
            var fields = ((NamedTupleExpr)response.Payload).Fields;
            var violation = And(Equal(fields["status"], RequireEnumPayloadValue(write, "status", "SUCCESS")),
                Not(new CollectionContainsExpr(prepared, fields["transId"])));
            return new AutomatonMonitorGuidance(start,
                new Transition(start, waiting, Input(initialize), True, new ConcreteExpr(new PSet(), setType)),
                new Transition(waiting, waiting, reply, True,
                    new SetAddExpr(prepared, ((NamedTupleExpr)reply.Payload).Fields["transId"])),
                new Transition(waiting, waiting, Input(acknowledge), True, prepared),
                new Transition(waiting, waiting, response, Not(violation), prepared),
                new Transition(waiting, target, response, violation));
        }

        private static bool HandlesEvent(State state, ASTEvent eventType) =>
            state.AllEventHandlers.Any(handler => handler.Key == eventType &&
                handler.Value is EventDoAction or EventGotoState);

        private static void RequireIntegerPayloadField(ASTEvent eventType, string fieldName)
        {
            if (eventType.PayloadType?.Canonicalize() is not NamedTupleType payloadType ||
                !payloadType.LookupEntry(fieldName, out var entry) || !entry.Type.IsSameTypeAs(PrimitiveType.Int))
            {
                throw new PInternalException($"Guidance requires event '{eventType.Name}' to have an integer " +
                    $"'{fieldName}' payload field.");
            }
        }

        private static ConcreteExpr RequireEnumPayloadValue(ASTEvent eventType, string fieldName, string valueName)
        {
            if (eventType.PayloadType?.Canonicalize() is NamedTupleType payloadType &&
                payloadType.LookupEntry(fieldName, out var field) &&
                field.Type.Canonicalize() is EnumType enumType &&
                enumType.EnumDecl.Values.SingleOrDefault(value => value.Name == valueName) is { } element)
            {
                return new ConcreteExpr((PInt)element.Value, enumType);
            }

            throw new PInternalException(
                $"Guidance requires event '{eventType.Name}' to have enum value '{valueName}' for '{fieldName}'.");
        }

        /// <summary>
        /// Returns whether the given event is handled by the given monitor at the 
        /// given state.
        /// </summary>
        internal static bool EventHandledByMonitor(RuntimeEvent e, Machine monitorAST, State monitorState)
        {
            if (e == null ||
                !IsEventObserved(e, monitorAST))
                return false;

            return monitorState.AllEventHandlers.Any(handler =>
                EventTypeMatches(handler.Key, e) &&
                handler.Value is not EventIgnore);
        }

        /// <summary>
        /// Returns whether the given event is observed by the monitor.
        /// </summary>
        internal static bool IsEventObserved(RuntimeEvent e, Machine monitorAST)
        {
            return monitorAST.Observes.Events.Any(ev => EventTypeMatches(ev, e));
        }

        internal static bool EventTypeMatches(ASTEvent expected, RuntimeEvent actual)
        {
            if (expected.IsHaltEvent)
                return actual is PHalt;

            if (expected.IsNullEvent)
                return actual is DefaultEvent;

            return string.Equals(expected.Name, actual.GetType().Name, StringComparison.Ordinal);
        }
    }
}
