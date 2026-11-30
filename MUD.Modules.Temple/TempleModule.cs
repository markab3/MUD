using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grpc.Core;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Temple
{
    /// <summary>
    /// The temple module (card P5-2, MODULES section 8): trapped rooms that drop a walker into a pit, and a lever that disarms a group of
    /// traps until they rearm by themselves. Flavor only: nothing is ever blocked when the module is down (D60, fail open).
    /// This class is the wiring: the module name, the capabilities, the registration of its two behaviors (Behaviors/), and the module's own
    /// start-up reconciliation and rearm timers, which are not part of any one behavior. The state both behaviors share is TempleState (State/).
    ///
    /// Behavior types (builders attach them with the creator behavior command):
    ///   DesertTempleTrap   Behaviors/TempleTrapBehavior.cs   hook living.enter, Before phase: an armed trap drops the walker into the pit room.
    ///   TempleLeverRoom    Behaviors/TempleLeverBehavior.cs  hook command.entered: a lever that disarms the traps of its list.
    ///
    /// Where state lives (D13). Snapshots carry core components only (D57) and core does not yet answer GetEntity, so the module decides
    /// from its own state documents and never reads a component back:
    ///   State documents "traps" and "levers"  the spent ones; absent means armed or ready (see TempleState)
    ///   Component temple.trap { armed, group }  on a trap room, shown to builders and other behaviors
    ///   Component temple.lever { pulled }       on the lever room
    /// Times are Unix milliseconds. State is written BEFORE the components that mirror it, so after a crash the world is behind state and
    /// the start-up reconciliation (OnStart) brings it level; it is idempotent. Timers do not survive a restart (D74): OnStart recreates them.
    ///
    /// Capabilities requested: emit:entity.move, emit:component.set, emit:message.send, state, timer.schedule, read.
    /// </summary>
    public sealed class TempleModule
    {
        public const string ModuleName = "temple";
        public const string TrapType = TempleTrapBehavior.TypeName;
        public const string LeverType = TempleLeverBehavior.TypeName;

        public const string TrapComponent = TempleState.TrapComponent;
        public const string LeverComponent = TempleState.LeverComponent;
        public const string TrapsKey = TempleState.TrapsKey;
        public const string LeversKey = TempleState.LeversKey;
        public const string TrapReason = TempleTrapBehavior.Reason;

        public const string DefaultActorMessage = TempleTrapBehavior.DefaultActorMessage;
        public const string DefaultRoomMessage = TempleTrapBehavior.DefaultRoomMessage;
        public const string LeverRefusedMessage = TempleLeverBehavior.RefusedMessage;
        public const string LeverPulledMessage = TempleLeverBehavior.PulledMessage;
        public const int DefaultRearmSeconds = 600;

        private readonly TempleState _state;

        public TempleModule(Func<DateTimeOffset> clock = null, int defaultRearmSeconds = DefaultRearmSeconds)
        {
            _state = new TempleState(clock ?? (() => DateTimeOffset.UtcNow), defaultRearmSeconds > 0 ? defaultRearmSeconds : DefaultRearmSeconds);
        }

        /// <summary>The trap rooms the module currently holds as spent. For tests and the log.</summary>
        public IReadOnlyCollection<string> SpentTraps { get { return _state.Traps.Keys.ToList(); } }

        /// <summary>The lever rooms the module currently holds as pulled. For tests and the log.</summary>
        public IReadOnlyCollection<string> PulledLevers { get { return _state.Levers.Keys.ToList(); } }

        public static ModuleDefinition Define(TempleModule instance = null)
        {
            TempleModule module = instance ?? new TempleModule();
            return ModuleDefinition.Create(ModuleName, "1.0.0")
                .Request("emit:entity.move", "emit:component.set", "emit:message.send", "state", "timer.schedule", "read")
                .Behavior(new TempleTrapBehavior(module._state))
                .Behavior(new TempleLeverBehavior(module._state))
                .Start(module.OnStartAsync)
                .Timer(module.OnTimerAsync);
        }

        private long Now { get { return _state.Now; } }

        // ================= start-up reconciliation (D13, D74) =================

        private async Task OnStartAsync(ModuleContext context)
        {
            if (!context.IsGranted("state") || !context.IsGranted("timer.schedule"))
            {
                context.Log("The temple module needs the 'state' and 'timer.schedule' capabilities; without them no trap or lever will work.");
                return;
            }

            await TempleState.LoadAsync(context, TrapsKey, _state.Traps);
            await TempleState.LoadAsync(context, LeversKey, _state.Levers);
            long now = Now;

            // Spent traps: past due ones are rearmed at once, the others are shown as spent again and get their timer back.
            foreach (KeyValuePair<string, Spent> entry in _state.Traps.ToList())
            {
                if (entry.Value.RearmAt <= now)
                {
                    _state.Traps.Remove(entry.Key);
                    await context.SetComponentAsync(entry.Key, TrapComponent, TempleState.TrapData(true, entry.Value.Group));
                    continue;
                }
                await context.SetComponentAsync(entry.Key, TrapComponent, TempleState.TrapData(false, entry.Value.Group));
                await TempleState.ScheduleAsync(context, TempleState.TrapTimerPrefix + entry.Key, entry.Value.RearmAt, entry.Key);
            }

            foreach (KeyValuePair<string, Spent> entry in _state.Levers.ToList())
            {
                if (entry.Value.RearmAt <= now)
                {
                    _state.Levers.Remove(entry.Key);
                    await context.SetComponentAsync(entry.Key, LeverComponent, TempleState.LeverData(false));
                    continue;
                }
                await context.SetComponentAsync(entry.Key, LeverComponent, TempleState.LeverData(true));
                await TempleState.ScheduleAsync(context, TempleState.LeverTimerPrefix + entry.Key, entry.Value.RearmAt, entry.Key);
            }

            await SweepOrphansAsync(context);
            await TempleState.SaveAsync(context, TrapsKey, _state.Traps);
            await TempleState.SaveAsync(context, LeversKey, _state.Levers);
            context.Log("Temple reconciled: " + _state.Traps.Count + " spent trap(s), " + _state.Levers.Count + " pulled lever(s).");
        }

        // Components the state documents do not know (a lost document, a hand edit): put back to the resting value. Needs core to answer
        // QueryEntities (D58); core answers Unimplemented today, so the sweep is logged and skipped.
        private async Task SweepOrphansAsync(ModuleContext context)
        {
            if (!context.IsGranted("read")) { return; }
            try
            {
                string token = null;
                do
                {
                    QueryEntitiesReply reply = await context.QueryEntitiesAsync(component: TrapComponent, pageToken: token);
                    foreach (EntityView entity in reply.Entities)
                    {
                        if (_state.Traps.ContainsKey(entity.EntityId)) { continue; }
                        context.Log("Rearming an orphaned trap at " + entity.EntityId + ".");
                        await context.SetComponentAsync(entity.EntityId, TrapComponent, TempleState.TrapData(true, string.Empty));
                    }
                    token = string.IsNullOrEmpty(reply.NextPageToken) ? null : reply.NextPageToken;
                } while (token != null);

                token = null;
                do
                {
                    QueryEntitiesReply reply = await context.QueryEntitiesAsync(component: LeverComponent, pageToken: token);
                    foreach (EntityView entity in reply.Entities)
                    {
                        if (_state.Levers.ContainsKey(entity.EntityId)) { continue; }
                        context.Log("Resetting an orphaned lever at " + entity.EntityId + ".");
                        await context.SetComponentAsync(entity.EntityId, LeverComponent, TempleState.LeverData(false));
                    }
                    token = string.IsNullOrEmpty(reply.NextPageToken) ? null : reply.NextPageToken;
                } while (token != null);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Unimplemented)
            {
                context.Log("Core does not answer QueryEntities yet: the sweep for orphaned temple components is skipped.");
            }
            catch (RpcException ex)
            {
                context.Log("The sweep for orphaned temple components failed: " + ex.Status.Detail);
            }
        }

        // ================= timers =================

        private async Task OnTimerAsync(TimerFired fired, ModuleContext context)
        {
            if (!context.IsGranted("state") || !context.IsGranted("timer.schedule") || fired.TimerId == null) { return; }

            if (fired.TimerId.StartsWith(TempleState.TrapTimerPrefix, StringComparison.Ordinal))
            {
                await RearmTrapAsync(context, fired.TimerId.Substring(TempleState.TrapTimerPrefix.Length));
            }
            else if (fired.TimerId.StartsWith(TempleState.LeverTimerPrefix, StringComparison.Ordinal))
            {
                await ResetLeverAsync(context, fired.TimerId.Substring(TempleState.LeverTimerPrefix.Length));
            }
        }

        // Idempotent (D11): a trap that is not spent does nothing.
        private async Task RearmTrapAsync(ModuleContext context, string roomId)
        {
            Spent spent;
            if (!_state.Traps.TryGetValue(roomId, out spent)) { return; }
            if (spent.RearmAt > Now + 50)
            {
                // Spent again since this timer was set (sprung after a lever disarm, or the reverse): the later time is the one that counts.
                await TempleState.ScheduleAsync(context, TempleState.TrapTimerPrefix + roomId, spent.RearmAt, roomId);
                return;
            }
            _state.Traps.Remove(roomId);
            if (!await TempleState.SaveAsync(context, TrapsKey, _state.Traps)) { _state.Traps[roomId] = spent; return; }
            await context.SetComponentAsync(roomId, TrapComponent, TempleState.TrapData(true, spent.Group));
        }

        private async Task ResetLeverAsync(ModuleContext context, string roomId)
        {
            Spent spent;
            if (!_state.Levers.TryGetValue(roomId, out spent)) { return; }
            if (spent.RearmAt > Now + 50)
            {
                await TempleState.ScheduleAsync(context, TempleState.LeverTimerPrefix + roomId, spent.RearmAt, roomId);
                return;
            }
            _state.Levers.Remove(roomId);
            if (!await TempleState.SaveAsync(context, LeversKey, _state.Levers)) { _state.Levers[roomId] = spent; return; }
            await context.SetComponentAsync(roomId, LeverComponent, TempleState.LeverData(false));
        }
    }
}
