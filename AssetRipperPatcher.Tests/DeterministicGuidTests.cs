using AssetRipper.Assets.Bundles;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Project;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipper.IO.Files;
using AssetRipper.Primitives;
using AssetRipper.SourceGenerated.Classes.ClassID_21;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

[NonParallelizable]
public class DeterministicGuidTests
{
    [TestCase("0", true)]
    [TestCase("2147483647", true)]
    [TestCase("2147483648", false)]
    [TestCase("-1", false)]
    [TestCase("1.2", false)]
    [TestCase("", false)]
    public void SeedInputHonorsTheSettingsBounds(string value, bool valid)
        => Assert.That(PatcherSettings.TryParseGuidSeed(value, out _), Is.EqualTo(valid));

    [Test]
    public void SeedSwitchEnablesDeterministicGuidsAndKeepsPositionalArguments()
    {
        var before = (AppState.DeterministicGuid, AppState.GuidSeed,
            AppState.DeterministicGuidFromCommandLine, AppState.GuidSeedFromCommandLine);
        try
        {
            AppState.DeterministicGuid = AppState.GuidSeedFromCommandLine = false;
            AppState.GuidSeed = 7;
            var arguments = CommandLineOptions.Apply(["input", "--deterministic-guid", "output"]);
            Assert.That(arguments, Is.EqualTo(new[] { "input", "output" }));
            Assert.That(AppState.DeterministicGuid, Is.True);
            Assert.That(AppState.GuidSeedFromCommandLine, Is.False);
            Assert.That(AppState.GuidSeed, Is.EqualTo(7));
            AppState.DeterministicGuid = false;
            arguments = CommandLineOptions.Apply(["--guid-seed=42", "input", "output"]);
            Assert.That(arguments, Is.EqualTo(new[] { "input", "output" }));
            Assert.That(AppState.DeterministicGuid, Is.True);
            Assert.That(AppState.GuidSeedFromCommandLine, Is.True);
            Assert.That(AppState.GuidSeed, Is.EqualTo(42));
        }
        finally
        {
            (AppState.DeterministicGuid, AppState.GuidSeed, AppState.DeterministicGuidFromCommandLine,
                AppState.GuidSeedFromCommandLine) = before;
        }
    }

    [Test]
    public void SameNameAssetsKeepDistinctGuidsAndExternalPointersAcrossReordering()
    {
        static (UnityGuid A, UnityGuid B) Export(int seed, bool reverse)
        {
            GameBundle game = new();
            UnityVersion version = new(2022, 3);
            var file = game.AddNewProcessedCollection("Materials", version);
            var a = file.CreateMaterial();
            var b = file.CreateMaterial();
            a.Name = b.Name = "Shared";
            var exporter = new DefaultYamlExporter();
            var first = new AssetExportCollection<IMaterial>(exporter, a);
            var second = new AssetExportCollection<IMaterial>(exporter, b);
            List<IExportCollection> list = reverse ? [second, first] : [first, second];
            DeterministicGuidPatch.Assign(list, seed);
            FullConfiguration settings = new();
            settings.SetProjectSettings(version);
            var container = new ProjectAssetContainer(new ProjectExporter(settings, new BaseManager(_ => { })),
                settings, game.FetchAssets(), list) { CurrentCollection = first };
            Assert.That(container.CreateExportPointer(b).GUID, Is.EqualTo(second.GUID));
            Assert.That(container.CreateExportPointer(a).GUID.IsZero, Is.True);
            Assert.That(first.GUID, Is.Not.EqualTo(second.GUID));
            return (first.GUID, second.GUID);
        }
        var original = Export(123, false);
        Assert.That(Export(123, true), Is.EqualTo(original));
        Assert.That(Export(124, false), Is.Not.EqualTo(original));
    }

    [Test]
    public void SceneAndScriptFollowSeedWithoutOverwritingPredefinedScenes()
    {
        bool enabled = AppState.DeterministicGuid;
        int previous = AppState.GuidSeed;
        try
        {
            var script = new GameBundle().AddNewProcessedCollection("Scripts", new UnityVersion(2022, 3)).CreateMonoScript();
            script.AssemblyName = "Assembly-CSharp.dll";
            script.Namespace = "Example";
            script.ClassName_R = "Player";
            UnityGuid original = UnityGuid.NewGuid();
            UnityGuid guid = original;
            AppState.DeterministicGuid = false;
            DeterministicGuidPatch.ScriptGuid(script, ref guid);
            Assert.That(guid, Is.EqualTo(original));
            AppState.DeterministicGuid = true;
            AppState.GuidSeed = 42;
            DeterministicGuidPatch.SceneName("Test", ref guid);
            Assert.That(guid, Is.EqualTo(original));
            UnityGuid scene = default, fromPath = default;
            DeterministicGuidPatch.SceneName("Test", ref scene);
            DeterministicGuidPatch.ScenePath(@"Assets\Scenes\Test", ref fromPath);
            Assert.That(scene, Is.EqualTo(fromPath));
            Assert.That(scene.IsZero, Is.False);
            DeterministicGuidPatch.ScriptGuid(script, ref guid);
            var other = original;
            DeterministicGuidPatch.ScriptGuid(script, ref other);
            Assert.That(other, Is.EqualTo(guid));
            AppState.GuidSeed++;
            DeterministicGuidPatch.ScriptGuid(script, ref other);
            Assert.That(other, Is.Not.EqualTo(guid));
        }
        finally
        {
            AppState.DeterministicGuid = enabled;
            AppState.GuidSeed = previous;
        }
    }

    [Test]
    public void MissingScriptMetasUseRelativePathsAndExistingMetasArePreserved()
    {
        using var root = new TempDirectory();
        string Create(string project)
        {
            string folder = Directory.CreateDirectory(Path.Join(project, "Assets", "Scripts", "Assembly-CSharp")).FullName;
            string file = Path.Join(folder, "Helper.cs");
            File.WriteAllText(file, "");
            File.WriteAllText(file + ".meta", "original");
            DeterministicGuidPatch.CompleteScripts(project, LocalFileSystem.Instance, 3);
            Assert.That(File.ReadAllText(file + ".meta"), Is.EqualTo("original"));
            File.WriteAllText(Path.Join(folder, "Other.cs"), "");
            DeterministicGuidPatch.CompleteScripts(project, LocalFileSystem.Instance, 3);
            return File.ReadAllText(Path.Join(folder, "Other.cs.meta"));
        }
        var value = Create(Path.Join(root.Path, "a"));
        Assert.That(value, Does.Contain("MonoImporter:"));
        Assert.That(Create(Path.Join(root.Path, "b")), Is.EqualTo(value));
    }

    [Test]
    public void PluginMetasAreIndependentOfExportRoot()
    {
        using var root = new TempDirectory();
        var original = (AppState.DeterministicGuid, AppState.GuidSeed);
        try
        {
            AppState.DeterministicGuid = true;
            string Export(string folder, int seed)
            {
                AppState.GuidSeed = seed;
                string assets = Path.Join(root.Path, folder, "Assets");
                string plugin = Path.Join(assets, "Plugins", "x86_64", "sample.so");
                Directory.CreateDirectory(Path.GetDirectoryName(plugin)!);
                File.WriteAllBytes(plugin, [1]);
                NativePluginsPostProcess.Run(assets, new Dictionary<string, string>());
                return File.ReadLines(plugin + ".meta").Single(line => line.StartsWith("guid: "));
            }
            string first = Export("One", 123);
            Assert.That(Export("Two", 123), Is.EqualTo(first));
            Assert.That(Export("Three", 124), Is.Not.EqualTo(first));
        }
        finally
        {
            (AppState.DeterministicGuid, AppState.GuidSeed) = original;
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("GuidTests-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
