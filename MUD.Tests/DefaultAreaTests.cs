using System;
using System.IO;
using System.Linq;
using MUD.Core.Areas;
using MUD.Core.Generation.Terrains;
using Xunit;

namespace MUD.Tests
{
    // The default area (specs/ROOM_FILES.md "The default area") and the fresh-install seed. No database: in-memory stores.
    public class DefaultAreaTests
    {
        private static string RepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "MUD.sln"))) { dir = Path.GetDirectoryName(dir); }
            return dir;
        }

        [Fact]
        public void TheDefaultAreaIsCreatedOnce_NeverOverwritten()
        {
            var areas = new FakeAreaRepository();
            Assert.True(DefaultArea.Ensure(areas));
            areas.Items["default"].Name = "Renamed";
            Assert.False(DefaultArea.Ensure(areas));
            Assert.Equal("Renamed", areas.Items["default"].Name);
            Assert.False(DefaultArea.Ensure(null));
        }

        [Fact]
        public void AFreshInstallSeedsTheLibraryAndCreatesDefault()
        {
            var areas = new FakeAreaRepository();
            var store = new FakeLibraryStore();
            DefaultArea.Ensure(areas);
            var seeded = LibrarySeed.SeedIfFresh(store, areas, LibrarySeed.ReadEmbedded());
            Assert.True(seeded.Seeded);
            Assert.Empty(seeded.Errors);
            Assert.True(areas.Items.ContainsKey("default"));
            Assert.False(areas.Items.ContainsKey("sample_land"));
            Assert.NotEmpty(store.TerrainTypeTable.Items);
            Assert.All(store.TerrainTypeTable.Items.Keys, id => Assert.StartsWith("default.", id));
            Assert.NotEmpty(store.FragmentTable.Items);
            Assert.NotEmpty(store.FeatureTable.Items);
            Assert.NotEmpty(store.PhraseTable.Items);
            Assert.All(store.FragmentTable.Items.Values, f => Assert.StartsWith("default.", f.Terrain));
        }

        [Fact]
        public void TheShippedAppsettingsStartRoomIsTheDefaultHall_AndTheShippedFileDefinesIt()
        {
            string dir = RepoRoot();
            string settings = File.ReadAllText(Path.Combine(dir, "MUD.Main", "appsettings.json"));
            Assert.Contains("\"StartRoomKey\": \"default.hall\"", settings);
            Assert.False(File.Exists(Path.Combine(dir, "MUD.Main", "Content", "sample_area.yaml")));
            var parsed = MUD.Core.Import.AreaParser.Parse(File.ReadAllText(Path.Combine(dir, "MUD.Main", "Content", "default.yaml")));
            Assert.Empty(parsed.Errors);
            Assert.Equal(("default", "Default"), (parsed.Area.Prefix, parsed.Area.Name));
            Assert.Contains(parsed.Area.Rooms, r => r.FullKey == "default.hall");
        }

        [Fact]
        public void TheSampleLandMapHasPrefixDefault_AndSampleCityIsUntouched()
        {
            var maps = MapAreaReader.ReadDirectory(Path.Combine(RepoRoot(), "MUD.Main", "Content"));
            Assert.Equal("default", maps.Single(m => m.Name == "Sample Land").Prefix);
            Assert.Equal("sample_city", maps.Single(m => m.Name == "Sample City" || m.Prefix == "sample_city").Prefix);
        }
    }
}
