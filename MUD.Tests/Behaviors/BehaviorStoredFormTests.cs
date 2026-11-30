using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MUD.Core.GameObjects;
using Xunit;
using MUD.Core.Behaviors;
using MUD.Core.Behaviors.Rooms;

namespace MUD.Tests
{
    // Golden test for the reorganisation of behavior code into namespaces: the stored form of a behavior entry and of a room that carries
    // SecretExit entries must not depend on the CLR namespace of any type that moved (no _t discriminator, no type name in the document).
    public class BehaviorStoredFormTests
    {
        private const string SecretExitConfig = "{ \"discovery\" : \"hidden_lever\", \"to\" : \"cellar.vault\", \"open_for_s\" : 30 }";

        private static Room RoomWithSecretExit()
        {
            var room = new Room(null) { Id = "t.hall" };
            var config = BsonDocument.Parse(SecretExitConfig);
            room.AddBehavior(new BehaviorRef(BehaviorHooks.CommandEntered, SecretExitBehavior.Module, SecretExitBehavior.Type, 0, config));
            room.AddBehavior(new BehaviorRef(BehaviorHooks.Heartbeat, SecretExitBehavior.Module, SecretExitBehavior.Type, 0, config));
            return room;
        }

        [Fact]
        public void ARoomWithSecretExitEntriesIsStoredWithTheSameBehaviorsArray()
        {
            BsonDocument stored = RoomWithSecretExit().ToBsonDocument();
            string json = stored["behaviors"].ToJson(new JsonWriterSettings { OutputMode = JsonOutputMode.CanonicalExtendedJson });
            Assert.Equal(GoldenBehaviors, json);
            Assert.DoesNotContain("_t", json);
            Assert.DoesNotContain("MUD.Core", json);
        }

        [Fact]
        public void ARoomWithSecretExitEntriesReadsBackFromTheGoldenForm()
        {
            BsonDocument stored = RoomWithSecretExit().ToBsonDocument();
            Room back = BsonSerializer.Deserialize<Room>(stored);
            Assert.Equal(2, back.Behaviors.Count);
            Assert.Equal(BehaviorHooks.CommandEntered, back.Behaviors[0].Hook);
            Assert.Equal(SecretExitBehavior.Module, back.Behaviors[0].Module);
            Assert.Equal(SecretExitBehavior.Type, back.Behaviors[0].Type);
            Assert.Equal(BsonDocument.Parse(SecretExitConfig), back.Behaviors[1].Config);
        }

        private const string GoldenBehaviors = """[{ "hook" : "command.entered", "module" : "secretexit", "type" : "SecretExit", "priority" : { "$numberInt" : "0" }, "config" : { "discovery" : "hidden_lever", "to" : "cellar.vault", "open_for_s" : { "$numberInt" : "30" } }, "schemaVersion" : { "$numberInt" : "1" } }, { "hook" : "heartbeat", "module" : "secretexit", "type" : "SecretExit", "priority" : { "$numberInt" : "0" }, "config" : { "discovery" : "hidden_lever", "to" : "cellar.vault", "open_for_s" : { "$numberInt" : "30" } }, "schemaVersion" : { "$numberInt" : "1" } }]""";
    }
}
