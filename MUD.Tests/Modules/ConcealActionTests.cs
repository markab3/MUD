using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MUD.Contracts;
using MUD.Core.GameObjects;
using MUD.Modules.Sdk;
using Xunit;
using Mover = MUD.Tests.ModuleTestHarness.Mover;

namespace MUD.Tests
{
    /// <summary>The living.conceal emit action (specs/STEALTH.md) and its SDK helper, through the real module host.</summary>
    [Collection("World construction")] // World registers BSON class maps; constructing it in parallel races
    public class ConcealActionTests
    {
        // A module with the given name that, on start, conceals each target in turn and records the refusals it got back.
        private static async Task<List<string>> RunAsync(ModuleTestHarness harness, string moduleName, params string[] targets)
        {
            var refusals = new List<string>();
            var finished = false;
            ModuleDefinition definition = ModuleDefinition.Create(moduleName, "1.0.0")
                .Request("emit:living.conceal")
                .Start(async context =>
                {
                    foreach (string target in targets)
                    {
                        foreach (EmitRefusal refusal in await context.ConcealLivingAsync(target)) { lock (refusals) { refusals.Add(refusal.Reason); } }
                    }
                    finished = true;
                });
            await harness.StartAsync(definition);
            await harness.WaitForAsync(() => finished, "the module to finish emitting");
            harness.Pump();
            return refusals;
        }

        [Fact]
        public async Task TheActionHidesAPlayerOrNpcAndIsIdempotent()
        {
            using (var harness = new ModuleTestHarness("anything", "emit:living.conceal"))
            {
                Room hall = harness.NewRoom("t.hall");
                Mover ann = harness.Place(hall, "ann");
                Mover bob = harness.Place(hall, "bob");

                List<string> refusals = await RunAsync(harness, "anything", ann.Id, ann.Id);

                Assert.Empty(refusals);
                Assert.True(ann.IsHidden);
                Assert.False(bob.IsHidden);
                Assert.Empty(bob.MatchObjects("ann")); // "any module name": the action does not depend on who emits it
            }
        }

        [Fact]
        public async Task ATargetThatIsNotALivingOrDoesNotExistIsRefused()
        {
            using (var harness = new ModuleTestHarness("anything", "emit:living.conceal"))
            {
                Room hall = harness.NewRoom("t.hall");

                List<string> refusals = await RunAsync(harness, "anything", hall.Id, "living.nobody");

                Assert.Equal(2, refusals.Count);
                Assert.Contains("exactly one target, a living", refusals[0]);
                Assert.Contains("not found", refusals[1]);
            }
        }

        [Fact]
        public async Task WithoutTheGrantTheActionIsRefusedNamingIt()
        {
            using (var harness = new ModuleTestHarness("anything", ""))
            {
                Room hall = harness.NewRoom("t.hall");
                Mover ann = harness.Place(hall, "ann");

                List<string> refusals = await RunAsync(harness, "anything", ann.Id);

                Assert.Contains("emit:living.conceal", Assert.Single(refusals));
                Assert.False(ann.IsHidden);
            }
        }

        [Fact]
        public void TheSdkHelperBuildsOneTargetAndNoPayload()
        {
            EventRecord record = ModuleEvents.ConcealLiving("living.ann");

            Assert.Equal("living.conceal", record.Name);
            Assert.Equal(Phase.After, record.Phase);
            Assert.Equal(new[] { "living.ann" }, record.Targets.ToArray());
            Assert.Empty(record.Payload.Fields);
        }
    }
}
