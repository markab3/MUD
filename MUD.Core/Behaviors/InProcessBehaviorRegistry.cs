using System;
using System.Collections.Concurrent;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using MUD.Core.Behaviors.Catalogue;
using MUD.Core.Behaviors.Items;
using MUD.Core.Behaviors.Livings;
using MUD.Core.Behaviors.Rooms;

namespace MUD.Core.Behaviors
{
    // The (Module, Type) dictionary for behaviors whose code ships inside core (owner decisions D5, D49): the entity stores
    // only the reference, and the handler is looked up here at call time. It is the resolver the event dispatcher uses by
    // default. A (Module, Type) nothing is registered for is dormant: the entry stays on the entity, is skipped under the
    // hook's fail policy and is counted (D10, D60). In-process registration stays after phase 4 as the second adapter next
    // to out-of-process modules (D49); one contract, same lookup.
    public class InProcessBehaviorRegistry : IEventHandlerResolver
    {
        // The registry that core-shipped behaviors are registered in.
        public static readonly InProcessBehaviorRegistry Shared = CreateShared();

        private readonly ConcurrentDictionary<string, IEventHandler> _handlers =
            new ConcurrentDictionary<string, IEventHandler>(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, BehaviorInfo> _infos =
            new ConcurrentDictionary<string, BehaviorInfo>(StringComparer.Ordinal);

        // Registers a core-shipped behavior WITH its metadata (specs/BEHAVIOR_CATALOGUE.md): the (module, type) come from the info, and a
        // handler cannot be registered by production code without it. The info must be complete (title, summary, description, hooks,
        // applies_to, example, sound schema) or this throws, so a bad entry fails at start-up and in the catalogue test.
        // Registering the same (module, type) twice is a programming error.
        public void Register(BehaviorInfo info, IEventHandler handler)
        {
            if (info == null) { throw new ArgumentNullException(nameof(info)); }
            System.Collections.Generic.List<string> problems = BehaviorSchema.CompletenessProblems(info);
            if (problems.Count > 0)
            {
                throw new ArgumentException("The metadata of " + info.Module + " " + info.Type + " is not complete: " + string.Join("; ", problems) + ".", nameof(info));
            }
            Register(info.Module, info.Type, handler);
            _infos[Key(info.Module, info.Type)] = info;
        }

        // The metadata of every behavior registered with it, ordered by module then type (ordinal).
        public System.Collections.Generic.IReadOnlyList<BehaviorInfo> Catalogue()
        {
            return System.Linq.Enumerable.ToList(System.Linq.Enumerable.ThenBy(System.Linq.Enumerable.OrderBy(_infos.Values, i => i.Module, StringComparer.Ordinal), i => i.Type, StringComparer.Ordinal));
        }

        // Every registered (module, type), with or without metadata. Used by the completeness test: a handler without an info is a defect.
        internal System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>> RegisteredKeys()
        {
            var list = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
            foreach (string k in _handlers.Keys)
            {
                int at = k.IndexOf('\n');
                list.Add(new System.Collections.Generic.KeyValuePair<string, string>(k.Substring(0, at), k.Substring(at + 1)));
            }
            return list;
        }

        internal bool HasInfo(string module, string type) { return _infos.ContainsKey(Key(module, type)); }

        // Without metadata: only for tests that exercise dispatch (internal, so production code outside core cannot use it). Core's own
        // registrations go through the overload with the info; the catalogue test fails when CreateShared uses this one.
        internal void Register(string module, string type, IEventHandler handler)
        {
            if (string.IsNullOrEmpty(module)) { throw new ArgumentException("A module name is required.", nameof(module)); }
            if (string.IsNullOrEmpty(type)) { throw new ArgumentException("A type name is required.", nameof(type)); }
            if (handler == null) { throw new ArgumentNullException(nameof(handler)); }
            if (!_handlers.TryAdd(Key(module, type), handler))
            {
                throw new InvalidOperationException("A handler for " + module + " " + type + " is already registered.");
            }
        }

        // Convenience for a handler that only acts on a living's heartbeat.
        internal void RegisterHeartbeat(string module, string type, Action<Living, BehaviorRef> handler)
        {
            if (handler == null) { throw new ArgumentNullException(nameof(handler)); }
            Register(module, type, new LivingHeartbeatHandler(handler));
        }

        // False when nothing is registered for the entry: the entry is dormant and is skipped (owner decisions D10, D60).
        public bool TryResolve(string module, string type, out IEventHandler handler)
        {
            if (module == null || type == null)
            {
                handler = null;
                return false;
            }
            return _handlers.TryGetValue(Key(module, type), out handler);
        }

        private static string Key(string module, string type)
        {
            return module + "\n" + type;
        }

        private sealed class LivingHeartbeatHandler : IEventHandler
        {
            private readonly Action<Living, BehaviorRef> _action;

            public LivingHeartbeatHandler(Action<Living, BehaviorRef> action) { _action = action; }

            public void Handle(EventDelivery delivery)
            {
                var living = delivery.Party.Entity as Living;
                if (living != null) { _action(living, delivery.Entry); }
            }
        }

        // Internal so the catalogue test can build a fresh copy (other tests add their own handlers to Shared).
        internal static InProcessBehaviorRegistry CreateShared()
        {
            var registry = new InProcessBehaviorRegistry();
            registry.Register(BleedingBehavior.Info(), new BleedingBehavior());
            registry.Register(FoodBehavior.Info(), new FoodBehavior());
            registry.Register(SecretExitBehavior.Info(), new SecretExitBehavior());
            registry.Register(WandBehavior.Info(), new WandBehavior());
            return registry;
        }
    }
}
