using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using MUD.Modules.Sdk;

namespace MUD.Modules.Desert
{
    /// <summary>
    /// What the desert module remembers, kept in memory and mirrored to three state documents (D13). The two behaviors and the module's
    /// start and timers all work on it, which is why it sits in State/ and not inside one behavior:
    ///   State document "storms"   { "&lt;storm id&gt;": { room, ends_at, step_at, steps, intensity } }   see Storm
    ///   State document "spawner"  { next_spawn_at }
    ///   State document "blind"    { "&lt;living id&gt;": until }   the livings a storm scoured and when the component desert.sand_blind ends
    /// State is written BEFORE the components that mirror it (see DesertModule).
    /// </summary>
    internal sealed class DesertState
    {
        public const string StormsKey = "storms";
        public const string SpawnerKey = "spawner";
        public const string BlindKey = "blind";

        private readonly Func<DateTimeOffset> _clock;

        public DesertState(Func<DateTimeOffset> clock)
        {
            _clock = clock;
        }

        public Dictionary<string, Storm> Storms { get; } = new Dictionary<string, Storm>(StringComparer.Ordinal);

        public Dictionary<string, long> Blind { get; } = new Dictionary<string, long>(StringComparer.Ordinal);

        public long NextSpawnAt { get; set; }

        public long Now { get { return _clock().ToUnixTimeMilliseconds(); } }

        public static string BlindTimerId(string livingId) { return "blind-" + livingId; }

        public async Task LoadAsync(ModuleContext context)
        {
            Storms.Clear();
            Blind.Clear();
            NextSpawnAt = 0;

            Struct storms = await context.GetStateAsync(StormsKey);
            if (storms != null)
            {
                foreach (KeyValuePair<string, Value> field in storms.Fields)
                {
                    if (field.Value.KindCase != Value.KindOneofCase.StructValue) { continue; }
                    Struct body = field.Value.StructValue;
                    string room = Payloads.GetText(body, "room");
                    if (string.IsNullOrEmpty(room)) { continue; }
                    Storms[field.Key] = new Storm
                    {
                        Id = field.Key,
                        Room = room,
                        EndsAt = (long)Payloads.GetNumber(body, "ends_at", 0),
                        StepAt = (long)Payloads.GetNumber(body, "step_at", 0),
                        Steps = (int)Payloads.GetNumber(body, "steps", 0),
                        Intensity = Payloads.GetText(body, "intensity") ?? Storm.DefaultIntensity
                    };
                }
            }

            Struct blind = await context.GetStateAsync(BlindKey);
            if (blind != null)
            {
                foreach (KeyValuePair<string, Value> field in blind.Fields)
                {
                    if (field.Value.KindCase == Value.KindOneofCase.NumberValue) { Blind[field.Key] = (long)field.Value.NumberValue; }
                }
            }

            Struct spawner = await context.GetStateAsync(SpawnerKey);
            NextSpawnAt = (long)Payloads.GetNumber(spawner, "next_spawn_at", 0);
        }

        public async Task<bool> SaveStormsAsync(ModuleContext context)
        {
            var document = new Struct();
            foreach (Storm storm in Storms.Values)
            {
                document.Fields[storm.Id] = Value.ForStruct(Payloads.Map(("room", storm.Room), ("ends_at", storm.EndsAt), ("step_at", storm.StepAt), ("steps", storm.Steps), ("intensity", storm.Intensity)));
            }
            return await SaveAsync(context, StormsKey, document);
        }

        public async Task<bool> SaveBlindAsync(ModuleContext context)
        {
            var document = new Struct();
            foreach (KeyValuePair<string, long> entry in Blind) { document.Fields[entry.Key] = Value.ForNumber(entry.Value); }
            return await SaveAsync(context, BlindKey, document);
        }

        public async Task<bool> SaveSpawnerAsync(ModuleContext context)
        {
            return await SaveAsync(context, SpawnerKey, Payloads.Map(("next_spawn_at", NextSpawnAt)));
        }

        public static async Task ScheduleAsync(ModuleContext context, string timerId, long atUnixMilliseconds, Struct payload)
        {
            try { await context.ScheduleTimerAtAsync(timerId, DateTimeOffset.FromUnixTimeMilliseconds(atUnixMilliseconds), payload); }
            catch (ModuleCallException ex) { context.Log("Timer '" + timerId + "' was not scheduled: " + ex.Message); }
        }

        private static async Task<bool> SaveAsync(ModuleContext context, string key, Struct document)
        {
            try
            {
                await context.SetStateAsync(key, document);
                return true;
            }
            catch (ModuleCallException ex)
            {
                context.Log("The state document '" + key + "' was not saved: " + ex.Message);
                return false;
            }
        }
    }
}
