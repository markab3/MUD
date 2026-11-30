using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Behaviors;
using MUD.Core.Modules;
using MUD.Modules.Desert;
using MUD.Modules.Hello;
using MUD.Modules.Sdk;
using MUD.Modules.Temple;
using Xunit;
using MUD.Core.Behaviors.Catalogue;
using MUD.Core.Behaviors.Items;
using MUD.Core.Behaviors.Livings;
using MUD.Core.Behaviors.Rooms;

namespace MUD.Tests
{
    // The source file of a behavior (specs/BEHAVIOR_CATALOGUE.md "Source file"): captured at build time by [CallerFilePath], made repository-relative in
    // ONE helper (SourcePaths), carried through BehaviorInfo, --describe and ListBehaviors. No hand-typed path exists to rot.
    public class BehaviorSourceFileTests
    {
        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
            Assert.NotNull(dir);
            return dir.FullName;
        }

        [Theory]
        [InlineData(@"C:\Users\mark\source\MUD\MUD.Core\Components\SecretExitBehavior.cs", "MUD.Core/Components/SecretExitBehavior.cs")]
        [InlineData(@"D:\a\1\s\MUD.Modules.Desert\DesertModule.cs", "MUD.Modules.Desert/DesertModule.cs")]
        [InlineData("/home/mark/Repos/MUD/MUD.Core/Components/FoodBehavior.cs", "MUD.Core/Components/FoodBehavior.cs")]
        [InlineData("/home/mark/Repos/MUD/.worktrees/t_30857e54/MUD.Modules.Temple/TempleModule.cs", "MUD.Modules.Temple/TempleModule.cs")]
        public void Relative_StripsEverythingBeforeTheProjectFolder_ForWindowsAndLinuxPaths(string absolute, string expected)
        {
            string relative = SourcePaths.Relative(absolute);
            Assert.Equal(expected, relative);
        }

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("/tmp/other/Thing.cs")]
        [InlineData(@"C:\src\Other\Thing.cs")]
        [InlineData("/home/a/MUD.Core")]   // the last part is the file name, never a project folder
        public void Relative_GivesNothing_WhenThereIsNoProjectFolder(string absolute)
        {
            Assert.Equal(string.Empty, SourcePaths.Relative(absolute));
        }

        [Theory]
        [InlineData("MUD.Core/Components/FoodBehavior.cs", true)]
        [InlineData("MUD.Modules.Desert/DesertModule.cs", true)]
        [InlineData("/etc/passwd", false)]
        [InlineData("MUD.Core/../secret.cs", false)]
        [InlineData("C:\\x\\y.cs", false)]
        [InlineData("MUD.Core/<b>.cs", false)]
        [InlineData("", false)]
        public void IsSafeRelative_AcceptsPlainRelativePaths_Only(string path, bool expected)
        {
            Assert.Equal(expected, SourcePaths.IsSafeRelative(path));
        }

        [Fact]
        public void Capture_NamesTheFileItIsCalledFrom_ExistingInTheRepository()
        {
            string captured = SourcePaths.Capture();
            Assert.Equal("MUD.Tests/BehaviorSourceFileTests.cs", captured);
            Assert.True(File.Exists(Path.Combine(Root(), captured.Replace('/', Path.DirectorySeparatorChar))));
        }

        [Fact]
        public void EveryCoreBehavior_NamesItsOwnClassFile_AndTheFileExists()
        {
            var expected = new[]
            {
                ("status", "Bleeding", "MUD.Core/Behaviors/Livings/BleedingBehavior.cs"),
                ("food", "Food", "MUD.Core/Behaviors/Items/FoodBehavior.cs"),
                ("secretexit", "SecretExit", "MUD.Core/Behaviors/Rooms/SecretExitBehavior.cs"),
                ("wand", "Wand", "MUD.Core/Behaviors/Items/WandBehavior.cs"),
            };
            var catalogue = InProcessBehaviorRegistry.Shared.Catalogue();
            foreach (var (module, type, path) in expected)
            {
                BehaviorInfo info = catalogue.Single(i => i.Type == type && i.Module == module);
                Assert.Equal(path, info.SourceFile);
                Assert.True(File.Exists(Path.Combine(Root(), path.Replace('/', Path.DirectorySeparatorChar))), path);
                // the class declaring the behavior lives in that file (so the path is the implementing class's file)
                string source = File.ReadAllText(Path.Combine(Root(), path.Replace('/', Path.DirectorySeparatorChar)));
                Assert.Contains("class " + type + "Behavior", source);
            }
            Assert.All(catalogue, i => Assert.NotEmpty(i.SourceFile));
        }

        [Fact]
        public void ModulesPrintTheirDeclaringFile_InDescribe_AndCoreReadsIt()
        {
            foreach (var (definition, file, expectedTypes) in new[]
            {
                (DesertModule.Define(), "MUD.Modules.Desert/DesertModule.cs", 2),
                (TempleModule.Define(), "MUD.Modules.Temple/TempleModule.cs", 2),
                (HelloModule.Define(), "MUD.Modules.Hello/HelloModule.cs", 1),
            })
            {
                string json = ModuleRunner.Describe(definition);
                ModuleDescription description = ModuleDescription.Parse(json, out _);
                Assert.Equal(expectedTypes, description.Behaviors.Count);
                Assert.All(description.Behaviors, b => Assert.Equal(file, b.SourceFile));
                Assert.True(File.Exists(Path.Combine(Root(), file.Replace('/', Path.DirectorySeparatorChar))), file);
            }
        }

        [Fact]
        public void AnOlderModuleWithoutSourceFile_StillParses_WithAnEmptyPath()
        {
            string json = "{\"name\":\"old\",\"version\":\"1\",\"contract_version\":" + ContractVersion.Current + ",\"behavior_types\":[\"A\"],\"required\":false,"
                + "\"behaviors\":[{\"type\":\"A\",\"title\":\"A\",\"summary\":\"s\",\"description\":\"d\",\"hooks\":[\"heartbeat\"],\"applies_to\":[\"room\"],\"config\":[],\"notes\":\"\"}]}";
            ModuleDescription description = ModuleDescription.Parse(json, out _);
            Assert.Single(description.Behaviors);
            Assert.Equal(string.Empty, description.Behaviors[0].SourceFile);
        }

        [Theory]
        [InlineData("/etc/passwd")]
        [InlineData("../../x.cs")]
        [InlineData("<script>.cs")]
        public void ASourceFileThatIsNotAPlainRelativePath_IsDropped_AndTheEntryStays(string bad)
        {
            string json = "{\"name\":\"odd\",\"version\":\"1\",\"contract_version\":" + ContractVersion.Current + ",\"behavior_types\":[\"A\"],\"required\":false,"
                + "\"behaviors\":[{\"type\":\"A\",\"title\":\"A\",\"summary\":\"s\",\"description\":\"d\",\"hooks\":[\"heartbeat\"],\"applies_to\":[\"room\"],\"config\":[],\"notes\":\"\",\"source_file\":" + JsonSerializer.Serialize(bad) + "}]}";
            ModuleDescription description = ModuleDescription.Parse(json, out _);
            Assert.Single(description.Behaviors);
            Assert.Equal(string.Empty, description.Behaviors[0].SourceFile);
        }

        [Fact]
        public void ListBehaviors_CarriesTheSourceFile_ForCoreEntries()
        {
            Assert.Equal("MUD.Core/Behaviors/Rooms/SecretExitBehavior.cs", SecretExitBehavior.Info().SourceFile);
            Assert.Contains("source_file = 16", File.ReadAllText(Path.Combine(Root(), "contracts", "mud", "admin.proto")));
        }
    }
}
