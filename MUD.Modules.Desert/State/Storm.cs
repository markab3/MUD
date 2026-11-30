using System.Collections.Generic;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using MUD.Contracts;
using MUD.Modules.Sdk;

namespace MUD.Modules.Desert
{
    /// <summary>
    /// One sandstorm. The module's state document "storms" holds { "&lt;storm id&gt;": { room, ends_at, step_at, steps, intensity } } (times are Unix milliseconds).
    /// The storm is shown in its room by the component desert.storm (player-visible, a builder can read it) and by a Feature identified by its short text (D71, D72).
    /// Both behaviors (DesertStormRoom moves it, DesertStormExposure reads where it is) and the module's start and timers work on storms, so the type sits in State/.
    /// </summary>
    internal sealed class Storm
    {
        public const string Component = "desert.storm";
        public const string FeatureText = "a wall of swirling sand";
        public const string DefaultIntensity = "moderate";

        public string Id;
        public string Room;
        public long EndsAt;
        public long StepAt;
        public int Steps;
        public string Intensity;

        public static string EndTimerId(string stormId) { return "storm-" + stormId + "-end"; }

        public Struct ComponentData()
        {
            return Payloads.Map(("storm_id", Id), ("step_at", StepAt), ("intensity", Intensity));
        }

        // The component and the Feature that show a storm in its room (D13, D72).
        public List<EventRecord> VisibleEvents()
        {
            return new List<EventRecord>
            {
                ModuleEvents.SetComponent(Room, Component, ComponentData()),
                ModuleEvents.AddFeature(Room, FeatureText,
                    longText: "The sand is so thick you can barely see your own hands.",
                    roomLine: "A wall of swirling sand roars through here.",
                    handles: new[] { "sand", "storm", "sandstorm", "wall" })
            };
        }

        public Task RemoveVisibleAsync(ModuleContext context)
        {
            return context.EmitAsync(ModuleEvents.RemoveComponent(Room, Component), ModuleEvents.RemoveFeature(Room, FeatureText));
        }
    }
}
