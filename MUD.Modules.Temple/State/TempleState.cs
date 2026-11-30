using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using MUD.Modules.Sdk;

namespace MUD.Modules.Temple
{
    /// <summary>One trap or lever that is spent (sprung, disarmed or pulled) until RearmAt (Unix milliseconds).</summary>
    internal sealed class Spent
    {
        public string Group;
        public long RearmAt;
    }

    /// <summary>
    /// What the temple module remembers: which traps and levers are spent. Both behaviors work on it (a lever disarms the traps of its list),
    /// and the module's start and timers rearm from it, which is why it sits in State/ and not inside one behavior. It is kept in memory and
    /// mirrored to two state documents (D13); absent means armed or ready:
    ///   State document "traps"   { "&lt;trap room id&gt;": { group, rearm_at } }
    ///   State document "levers"  { "&lt;lever room id&gt;": { group, rearm_at } }
    /// State is written BEFORE the components that mirror it (temple.trap, temple.lever), see TempleModule.
    /// </summary>
    internal sealed class TempleState
    {
        public const string TrapsKey = "traps";
        public const string LeversKey = "levers";
        public const string TrapComponent = "temple.trap";
        public const string LeverComponent = "temple.lever";
        public const string TrapTimerPrefix = "rearm-trap-";
        public const string LeverTimerPrefix = "rearm-lever-";

        private readonly Func<DateTimeOffset> _clock;

        public TempleState(Func<DateTimeOffset> clock, int defaultRearmSeconds)
        {
            _clock = clock;
            DefaultRearmSeconds = defaultRearmSeconds;
        }

        public int DefaultRearmSeconds { get; }

        public Dictionary<string, Spent> Traps { get; } = new Dictionary<string, Spent>(StringComparer.Ordinal);

        public Dictionary<string, Spent> Levers { get; } = new Dictionary<string, Spent>(StringComparer.Ordinal);

        public long Now { get { return _clock().ToUnixTimeMilliseconds(); } }

        public static Struct TrapData(bool armed, string group, string firedBy = null)
        {
            Struct data = Payloads.Map(("armed", armed), ("group", group ?? string.Empty));
            if (firedBy != null) { data.Fields["fired_by"] = Value.ForString(firedBy); }
            return data;
        }

        public static Struct LeverData(bool pulled)
        {
            return Payloads.Map(("pulled", pulled));
        }

        public static async Task LoadAsync(ModuleContext context, string key, Dictionary<string, Spent> target)
        {
            target.Clear();
            Struct document = await context.GetStateAsync(key);
            if (document == null) { return; }
            foreach (KeyValuePair<string, Value> field in document.Fields)
            {
                if (field.Value.KindCase != Value.KindOneofCase.StructValue) { continue; }
                Struct body = field.Value.StructValue;
                target[field.Key] = new Spent { Group = Payloads.GetText(body, "group") ?? string.Empty, RearmAt = (long)Payloads.GetNumber(body, "rearm_at", 0) };
            }
        }

        public static async Task ScheduleAsync(ModuleContext context, string timerId, long atUnixMilliseconds, string roomId)
        {
            try { await context.ScheduleTimerAtAsync(timerId, DateTimeOffset.FromUnixTimeMilliseconds(atUnixMilliseconds), Payloads.Map(("room", roomId))); }
            catch (ModuleCallException ex) { context.Log("Timer '" + timerId + "' was not scheduled: " + ex.Message); }
        }

        public static async Task<bool> SaveAsync(ModuleContext context, string key, Dictionary<string, Spent> entries)
        {
            var document = new Struct();
            foreach (KeyValuePair<string, Spent> entry in entries)
            {
                document.Fields[entry.Key] = Value.ForStruct(Payloads.Map(("group", entry.Value.Group), ("rearm_at", entry.Value.RearmAt)));
            }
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
