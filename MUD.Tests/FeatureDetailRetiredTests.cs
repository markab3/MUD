using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Google.Protobuf;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Generation.Terrains;
using Xunit;

namespace MUD.Tests
{
    // A feature has ONE look text, `long` (specs/ROOM_FILES.md 4.4); the retired `detail` is ignored on read and reserved in the proto.
    public class FeatureDetailRetiredTests
    {
        private static BsonDocument FeatureDoc(string shortText, string longText, BsonValue detail, string templateId = null, int? templateVersion = null)
        {
            var d = new BsonDocument { { "_id", "r#" + shortText }, { "ShortDescription", shortText }, { "LongDescription", longText }, { "RoomLine", "line" }, { "Handles", new BsonArray { "h" } } };
            if (detail != null) { d["DetailDescription"] = detail; }
            if (templateId != null) { d["TemplateId"] = templateId; d["TemplateVersion"] = templateVersion; }
            return d;
        }

        [Fact]
        public void AStoredRoomDocumentWithADetailElementStillDeserialises_AndIgnoresIt()
        {
            // A stored document that still carries the retired element: it is ignored, never an exception.
            var doc = FeatureDoc("table", "old long", "the detail");
            var feature = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<MUD.Core.GameObjects.Feature>(doc);
            Assert.Equal("old long", feature.Examine());
        }

        // ---- admin API compatibility

        [Fact]
        public void AnOldClientThatSendsDetailOnARoomFeatureIsIgnored()
        {
            var feature = new RoomFeature { Short = "a table", Long = "the look text", RoomLine = "line" };
            byte[] wire = feature.ToByteArray();
            // Field 4 (the retired detail), length-delimited "legacy", appended as an old client would send it.
            var legacy = new List<byte>(wire) { 0x22, 6 };
            legacy.AddRange(System.Text.Encoding.UTF8.GetBytes("legacy"));

            var parsed = RoomFeature.Parser.ParseFrom(legacy.ToArray());

            Assert.Equal("the look text", parsed.Long);
            Assert.Equal("line", parsed.RoomLine);
            Assert.DoesNotContain("legacy", parsed.ToString());
        }

        [Fact]
        public void AnOldClientThatSendsDetailOnAFeatureTemplateIsIgnored()
        {
            var record = new FeatureTemplateRecord { Id = "a", Short = "s", Long = "l" };
            var legacy = new List<byte>(record.ToByteArray()) { 0x42, 6 };   // field 8, length-delimited
            legacy.AddRange(System.Text.Encoding.UTF8.GetBytes("legacy"));

            var parsed = FeatureTemplateRecord.Parser.ParseFrom(legacy.ToArray());

            Assert.Equal("l", parsed.Long);
            Assert.DoesNotContain("legacy", parsed.ToString());
        }

        [Fact]
        public void TheProtoReservesDetailAndNeverReusesIt()
        {
            string proto = File.ReadAllText(Path.Combine(RepoRoot(), "contracts", "mud", "admin.proto"));
            Assert.Contains("reserved \"detail\";", proto);
            Assert.DoesNotContain("string detail =", proto.Replace("string detail = 3;", string.Empty));   // RoomGenLine.detail (an unrelated outcome note) stays
        }

        // ---- the guard: no code knows DetailDescription / GetDetailDescription any more

        [Fact]
        public void NoSourceFileReferencesDetailDescription()
        {
            string root = RepoRoot();
            var allowed = new[] { "FeatureDetailRetiredTests.cs", "FeatureYamlTests.cs" };
            var offenders = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".cs") || f.EndsWith(".razor") || f.EndsWith(".proto"))
                .Select(f => f.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar))
                .Where(rel => !rel.Split(Path.DirectorySeparatorChar).Any(part => part == "obj" || part == "bin" || part == ".worktrees"))
                .Where(rel => !allowed.Contains(Path.GetFileName(rel)))
                .Where(rel => File.ReadAllText(Path.Combine(root, rel)).Contains("DetailDescription"))
                .ToList();
            Assert.True(Directory.EnumerateFiles(root, "Feature.cs", SearchOption.AllDirectories).Any(), "the guard must actually see the source tree");
            Assert.True(offenders.Count == 0, "DetailDescription is retired (one look text, LongDescription); found in: " + string.Join(", ", offenders));
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }
    }
}
