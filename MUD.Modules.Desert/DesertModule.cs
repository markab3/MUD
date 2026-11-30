using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Desert
{
    /// <summary>
    /// The desert module (card P5-1, MODULES section 7): a sandstorm appears now and then, drifts from room to room, scours the livings
    /// who walk into its room, and ends by itself (D11: the effect times itself out and undoes itself idempotently).
    /// This class is the wiring: the module name, the capabilities, the registration of its two behaviors (Behaviors/), and the module's own
    /// start-up reconciliation, timers and storm spawning, which are not part of any one behavior. The state both behaviors share is DesertState (State/).
    ///
    /// Behavior types (builders attach them to exterior desert rooms with the creator behavior command):
    ///   DesertStormRoom      Behaviors/DesertStormRoomBehavior.cs      hook heartbeat. Moves the storm on to the next room of an authored list.
    ///   DesertStormExposure  Behaviors/DesertStormExposureBehavior.cs  hook living.enter, After phase. Scours a living who arrives in the storm's room.
    ///
    /// Where state lives (D13):
    ///   Component desert.storm on the room holding the storm   { storm_id, step_at, intensity }          player-visible, a builder can read it.
    ///   Component desert.sand_blind on a scoured living        { until, storm_id }
    ///   Feature   "a wall of swirling sand" on the storm room  shown by look (D71, D72); identified by its short text.
    ///   State documents "storms", "spawner", "blind"           see DesertState
    ///
    /// Snapshots carry core components only (D57), so the module decides from its own state documents and never needs to read the storm
    /// component back. State is written BEFORE the components that mirror it: a crash between the two leaves state ahead of the world,
    /// and the start-up reconciliation (OnStart) makes the world match state again. Reconciliation is idempotent: running it twice changes nothing.
    /// The one thing state cannot reveal is a component left on an entity that state does not know (a lost state document, a hand edit);
    /// OnStart sweeps for those with QueryEntities (D58) when core answers it. Core answers Unimplemented today, so the sweep is logged and skipped.
    ///
    /// Capabilities requested: emit:component.set, emit:component.remove, emit:message.send, emit:feature.add, emit:feature.remove, state, timer.schedule, read.
    /// The module is flavor only (D60: fail open): when it is down nothing is blocked and nobody is told anything.
    /// </summary>
    public sealed class DesertModule
    {
        public const string ModuleName = "desert";
        public const string StormRoomType = DesertStormRoomBehavior.TypeName;
        public const string StormExposureType = DesertStormExposureBehavior.TypeName;

        public const string StormComponent = Storm.Component;
        public const string SandBlindComponent = DesertStormExposureBehavior.SandBlindComponent;
        public const string StormsKey = DesertState.StormsKey;
        public const string SpawnerKey = DesertState.SpawnerKey;
        public const string BlindKey = DesertState.BlindKey;
        public const string SpawnTimerId = "storm-spawn";
        public const string StormFeatureText = Storm.FeatureText;

        private readonly DesertSettings _settings;
        private readonly Random _random;
        private readonly DesertState _state;

        public DesertModule(DesertSettings settings = null, Func<DateTimeOffset> clock = null, Random random = null)
        {
            _settings = settings ?? new DesertSettings();
            _random = random ?? new Random();
            _state = new DesertState(clock ?? (() => DateTimeOffset.UtcNow));
        }

        /// <summary>The storms the module currently knows: storm id to room id. For tests and the log.</summary>
        public IReadOnlyDictionary<string, string> StormRooms
        {
            get { return _state.Storms.ToDictionary(pair => pair.Key, pair => pair.Value.Room, StringComparer.Ordinal); }
        }

        public static ModuleDefinition Define(DesertModule instance = null)
        {
            DesertModule module = instance ?? new DesertModule();
            return ModuleDefinition.Create(ModuleName, "1.0.0")
                .Request("emit:component.set", "emit:component.remove", "emit:message.send", "emit:feature.add", "emit:feature.remove", "state", "timer.schedule", "read")
                .Behavior(new DesertStormRoomBehavior(module._state, module._settings))
                .Behavior(new DesertStormExposureBehavior(module._state, module._settings))
                .Start(module.OnStartAsync)
                .Timer(module.OnTimerAsync);
        }

        private long Now { get { return _state.Now; } }

        // ================= start-up reconciliation (D13, D74) =================

        private async Task OnStartAsync(ModuleContext context)
        {
            if (!context.IsGranted("state") || !context.IsGranted("timer.schedule"))
            {
                context.Log("The desert module needs the 'state' and 'timer.schedule' capabilities; without them no storm will run.");
                return;
            }

            await _state.LoadAsync(context);
            long now = Now;

            // Storms: finished ones are cleaned up, running ones are made visible again and their end timers recreated (timers do not survive a reconnect, D74).
            foreach (Storm storm in _state.Storms.Values.ToList())
            {
                if (storm.EndsAt <= now)
                {
                    await storm.RemoveVisibleAsync(context);
                    _state.Storms.Remove(storm.Id);
                    continue;
                }
                await context.EmitAsync(storm.VisibleEvents());
                await DesertState.ScheduleAsync(context, Storm.EndTimerId(storm.Id), storm.EndsAt, Payloads.Map(("storm", storm.Id)));
            }

            // Scoured livings: past due ones lose the component, the others get their timer back.
            foreach (KeyValuePair<string, long> entry in _state.Blind.ToList())
            {
                if (entry.Value <= now)
                {
                    await context.RemoveComponentAsync(entry.Key, SandBlindComponent);
                    _state.Blind.Remove(entry.Key);
                    continue;
                }
                await DesertState.ScheduleAsync(context, DesertState.BlindTimerId(entry.Key), entry.Value, Payloads.Map(("living", entry.Key)));
            }

            await SweepOrphansAsync(context);

            // The spawner: keep the saved time when there is one (past means soon), otherwise start a full interval from now.
            if (_state.NextSpawnAt <= 0) { _state.NextSpawnAt = now + _settings.SpawnIntervalSeconds * 1000L; }
            await DesertState.ScheduleAsync(context, SpawnTimerId, _state.NextSpawnAt, null);

            await _state.SaveStormsAsync(context);
            await _state.SaveBlindAsync(context);
            await _state.SaveSpawnerAsync(context);
            context.Log("Desert reconciled: " + _state.Storms.Count + " storm(s), " + _state.Blind.Count + " scoured living(s).");
        }

        // Components the state documents do not know. Needs core to answer QueryEntities (D58); today it answers Unimplemented.
        private async Task SweepOrphansAsync(ModuleContext context)
        {
            if (!context.IsGranted("read")) { return; }
            try
            {
                string token = null;
                do
                {
                    QueryEntitiesReply reply = await context.QueryEntitiesAsync(component: StormComponent, pageToken: token);
                    foreach (EntityView entity in reply.Entities)
                    {
                        if (_state.Storms.Values.Any(storm => storm.Room == entity.EntityId)) { continue; }
                        context.Log("Removing an orphaned storm from " + entity.EntityId + ".");
                        await context.EmitAsync(ModuleEvents.RemoveComponent(entity.EntityId, StormComponent), ModuleEvents.RemoveFeature(entity.EntityId, StormFeatureText));
                    }
                    token = string.IsNullOrEmpty(reply.NextPageToken) ? null : reply.NextPageToken;
                } while (token != null);

                token = null;
                do
                {
                    QueryEntitiesReply reply = await context.QueryEntitiesAsync(component: SandBlindComponent, pageToken: token);
                    foreach (EntityView entity in reply.Entities)
                    {
                        if (_state.Blind.ContainsKey(entity.EntityId)) { continue; }
                        context.Log("Removing an orphaned sand blindness from " + entity.EntityId + ".");
                        await context.RemoveComponentAsync(entity.EntityId, SandBlindComponent);
                    }
                    token = string.IsNullOrEmpty(reply.NextPageToken) ? null : reply.NextPageToken;
                } while (token != null);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Unimplemented)
            {
                context.Log("Core does not answer QueryEntities yet: the sweep for orphaned desert components is skipped.");
            }
            catch (RpcException ex)
            {
                context.Log("The sweep for orphaned desert components failed: " + ex.Status.Detail);
            }
        }

        // ================= timers =================

        private async Task OnTimerAsync(TimerFired fired, ModuleContext context)
        {
            if (!context.IsGranted("state") || !context.IsGranted("timer.schedule")) { return; }

            if (fired.TimerId == SpawnTimerId)
            {
                await SpawnAsync(context);
                return;
            }

            string stormId = Payloads.GetText(fired.Payload, "storm");
            if (stormId == null && fired.TimerId != null && fired.TimerId.StartsWith("storm-", StringComparison.Ordinal) && fired.TimerId.EndsWith("-end", StringComparison.Ordinal))
            {
                stormId = fired.TimerId.Substring("storm-".Length, fired.TimerId.Length - "storm-".Length - "-end".Length);
            }
            if (stormId != null)
            {
                await EndStormAsync(context, stormId);
                return;
            }

            string livingId = Payloads.GetText(fired.Payload, "living");
            if (livingId == null && fired.TimerId != null && fired.TimerId.StartsWith("blind-", StringComparison.Ordinal))
            {
                livingId = fired.TimerId.Substring("blind-".Length);
            }
            if (livingId != null) { await EndBlindAsync(context, livingId); }
        }

        private async Task SpawnAsync(ModuleContext context)
        {
            long now = Now;
            _state.NextSpawnAt = now + _settings.SpawnIntervalSeconds * 1000L;
            await _state.SaveSpawnerAsync(context);
            await DesertState.ScheduleAsync(context, SpawnTimerId, _state.NextSpawnAt, null);

            if (_state.Storms.Count > 0) { return; } // one storm at a time
            if (_settings.StartRooms == null || _settings.StartRooms.Count == 0)
            {
                context.Log("No start rooms are configured; no storm is spawned.");
                return;
            }

            string room = _settings.StartRooms[_random.Next(_settings.StartRooms.Count)];
            var storm = new Storm
            {
                Id = "s" + now,
                Room = room,
                EndsAt = now + _settings.StormDurationSeconds * 1000L,
                StepAt = now + _settings.StepSeconds * 1000L,
                Steps = 0,
                Intensity = Storm.DefaultIntensity
            };
            _state.Storms[storm.Id] = storm;
            if (!await _state.SaveStormsAsync(context)) { _state.Storms.Remove(storm.Id); return; }

            var events = new List<EventRecord>(storm.VisibleEvents());
            events.Add(ModuleEvents.Message(room, "A sandstorm rolls in.", ModuleEvents.Room));
            await context.EmitAsync(events);
            await DesertState.ScheduleAsync(context, Storm.EndTimerId(storm.Id), storm.EndsAt, Payloads.Map(("storm", storm.Id)));
            context.Log("Storm " + storm.Id + " spawned in " + room + ".");
        }

        // Idempotent (D11): a storm that is already gone does nothing.
        private async Task EndStormAsync(ModuleContext context, string stormId)
        {
            Storm storm;
            if (!_state.Storms.TryGetValue(stormId, out storm)) { return; }
            _state.Storms.Remove(stormId);
            if (!await _state.SaveStormsAsync(context)) { _state.Storms[stormId] = storm; return; }
            await storm.RemoveVisibleAsync(context);
            await context.SendMessageAsync(storm.Room, "The sandstorm dies away.", ModuleEvents.Room);
            context.Log("Storm " + stormId + " ended in " + storm.Room + ".");
        }

        private async Task EndBlindAsync(ModuleContext context, string livingId)
        {
            long until;
            if (!_state.Blind.TryGetValue(livingId, out until)) { return; }
            if (until > Now + 50)
            {
                // Scoured again since this timer was set: the later end time is the one that counts.
                await DesertState.ScheduleAsync(context, DesertState.BlindTimerId(livingId), until, Payloads.Map(("living", livingId)));
                return;
            }
            _state.Blind.Remove(livingId);
            if (!await _state.SaveBlindAsync(context)) { _state.Blind[livingId] = until; return; }
            await context.RemoveComponentAsync(livingId, SandBlindComponent);
        }
    }
}
