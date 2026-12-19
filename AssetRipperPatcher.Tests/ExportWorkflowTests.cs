using AssetRipper.Assets.Bundles;
using AssetRipper.Checksum;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Project;
using AssetRipper.Export.UnityProjects.Scripts;
using AssetRipper.Primitives;
using AssetRipper.SourceGenerated;
using AssetRipper.SourceGenerated.Classes.ClassID_74;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipperPatcher.Api;
using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class ExportWorkflowTests
{
    private DirectoryInfo temp = null!;
    private string Root => Path.Join(temp.FullName, "Output");
    private string Assets => Path.Join(Root, "ExportedProject", "Assets");
    private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    [SetUp] public void SetUp()
    {
        temp = Directory.CreateTempSubdirectory("arp-workflow-");
        Directory.CreateDirectory(Assets);
    }
    [TearDown] public void Cleanup() => temp.Delete(true);

    [Test]
    public void MergeKeepsLocalChangesAndTimestamps()
    {
        string stage = Path.Join(temp.FullName, "Stage");
        Directory.CreateDirectory(stage);
        foreach (var name in new[] { "local", "same", "update" }) File.WriteAllText(Path.Join(stage, name), "old");
        ProjectOutput.Merge(stage, Root);
        File.WriteAllText(Path.Join(Root, "local"), "my changes");
        File.SetLastWriteTimeUtc(Path.Join(Root, "same"), DateTime.UnixEpoch);
        File.WriteAllText(Path.Join(stage, "same"), "old");
        File.WriteAllText(Path.Join(stage, "local"), "new");
        File.WriteAllText(Path.Join(stage, "update"), "new");
        var result = ProjectOutput.Merge(stage, Root);
        Assert.That(result.Protected, Is.EqualTo(new[] { "local" }));
        Assert.That(result.Unchanged, Is.EqualTo(1));
        Assert.That(File.ReadAllText(Path.Join(Root, "local")), Is.EqualTo("my changes"));
        Assert.That(File.ReadAllText(Path.Join(Root, "update")), Is.EqualTo("new"));
        Assert.That(File.GetLastWriteTimeUtc(Path.Join(Root, "same")), Is.EqualTo(DateTime.UnixEpoch));
    }

    [Test]
    public void FailedStageDoesNotTouchDestination()
    {
        string path = Path.Join(Assets, "sample.txt");
        File.WriteAllText(path, "old");
        Assert.Throws<IOException>(() => ProjectOutput.Run(Root, true, true, stage =>
        {
            File.WriteAllText(Path.Join(stage, "test"), "bad");
            throw new IOException();
        }));
        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        Assert.That(temp.GetDirectories().Length, Is.EqualTo(1));
    }

    private void Script(string name, string guid)
    {
        var path = Path.Join(Assets, name + ".cs");
        File.WriteAllText(path, "");
        File.WriteAllText(path + ".meta", "guid: " + guid);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ScriptsRequireUniqueFieldSet(bool ambiguous)
    {
        Script("Player", A);
        Script("Other", B);
        static string Doc(int id, string pointer) => $"--- !u!114 &{id}\nMonoBehaviour:\n  m_Script: {{{pointer}}}\n  m_Name: X\n  speed: 1\n  count: 2\n  target: 3\n";
        var path = Path.Join(Assets, "Test.unity");
        string valid = "fileID: 11500000, guid: " + A + ", type: 3";
        string text = "%YAML 1.1\n" + Doc(1, valid) + (ambiguous ? Doc(2, valid.Replace(A, B)) : "");
        File.WriteAllText(path, text + Doc(3, "fileID: 0"));
        ReferenceRepair.Run(Root, null, true);
        Assert.That(File.ReadAllText(path), Is.EqualTo(text + Doc(3, ambiguous ? "fileID: 0" : valid)));
    }

    [Test]
    public void RemapsMetaAndReferencesToExistingGuid()
    {
        Script("Player", B);
        var stage = Path.Join(temp.FullName, "stage");
        var folder = Path.Join(stage, "ExportedProject", "Assets");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, "Player.cs"), "");
        File.WriteAllText(Path.Join(folder, "Player.cs.meta"), "guid: " + A);
        string yaml = Path.Join(folder, "Test.prefab");
        File.WriteAllText(yaml, "%YAML 1.1\n--- !u!114 &1\nMonoBehaviour:\n  m_Script: {fileID: 99, guid: " + A + ", type: 3}\n");
        ReferenceRepair.Run(stage, Root, true);
        Assert.That(File.ReadAllText(yaml), Does.Contain("fileID: 11500000, guid: " + B));
        Assert.That(File.ReadAllText(Path.Join(folder, "Player.cs.meta")), Is.EqualTo("guid: " + B));
    }

    [Test]
    public void RepeatedExportKeepsCreationTimeAndDoesNotRewriteStringLiterals()
    {
        Script("Player", B);
        File.AppendAllText(Path.Join(Assets, "Player.cs.meta"), "\ntimeCreated: 10\n");
        string literal = "  text: \"{fileID: 11500000, guid: " + A + ", type: 3}\"\n";
        ProjectOutput.Run(Root, true, true, stage =>
        {
            var folder = Path.Join(stage, "ExportedProject", "Assets");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Join(folder, "Player.cs"), "");
            File.WriteAllText(Path.Join(folder, "Player.cs.meta"), $"guid: {A}\ntimeCreated: 20\n");
            File.WriteAllText(Path.Join(folder, "Test.asset"), "%YAML 1.1\n--- !u!114 &1\nMonoBehaviour:\n"
                + literal + "  list:\n  - {fileID: 11500000, guid: " + A + ", type: 3}\n");
        });
        Assert.That(File.ReadAllText(Path.Join(Assets, "Test.asset")), Does.Contain(literal).And.Contain("  - {fileID: 11500000, guid: " + B));
        Assert.That(File.ReadAllText(Path.Join(Root, ".arp-conflicts.json")), Is.EqualTo("[]"));
        Assert.That(File.ReadAllText(Path.Join(Assets, "Player.cs.meta")), Does.Contain("timeCreated: 10"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OnlyRepairKnownMainObjectOfMatchingClass(bool unique)
    {
        var target = Path.Join(Assets, "Example.mat");
        File.WriteAllText(target, "%YAML 1.1\n--- !u!21 &123\nMaterial:\n" + (unique ? "" : "--- !u!21 &124\nMaterial:\n"));
        File.WriteAllText(target + ".meta", $"guid: {A}\nNativeFormatImporter:\n  mainObjectFileID: 123\n");
        var path = Path.Join(Assets, "References.asset");
        string Input(int id) => "%YAML 1.1\n--- !u!114 &1\nMonoBehaviour:\n  x: {fileID: " + id + ", guid: " + A
            + ", type: 2}\n  y: {fileID: 2800000, guid: " + A + ", type: 2}\n";
        File.WriteAllText(path, Input(2100000));
        ReferenceRepair.Run(Root, null, true);
        Assert.That(File.ReadAllText(path), Is.EqualTo(Input(unique ? 123 : 2100000)));
    }

    [Test]
    [NonParallelizable]
    public void TargetedSelectorsAreCombinedAndExcludeGameWideCopies()
    {
        var assets = new GameBundle().AddNewProcessedCollection("Test", new UnityVersion(6000, 3));
        var go = assets.CreateGameObject();
        go.Name = "Example";
        go.OriginalPath = "Assets/Folder/Example.prefab";
        var old = (AssetTypeFilterPatch.Name, AssetTypeFilterPatch.Collection, AssetTypeFilterPatch.PathPattern, AssetTypeFilterPatch.PathId);
        try
        {
            var args = CommandLineOptions.Apply(["input", "output", "--collection=t?st", "--asset-name", "Ex*",
                "--asset-path", @"Assets\Folder\*", "--path-id", go.PathID.ToString()]);
            Assert.That(args, Is.EqualTo(new[] { "input", "output" }));
            Assert.That(AssetTypeFilterPatch.Matches(go), Is.True);
            AssetTypeFilterPatch.PathId = go.PathID + 1;
            Assert.That(AssetTypeFilterPatch.Matches(go), Is.False);
            IEnumerable<IPostExporter> post = [new StreamingAssetsPostExporter(), new DllPostExporter(), new TmpFontRepairExporter()];
            AssetTypeFilterPatch.SkipWholeGameCopies(ref post);
            AddressableCatalogPatch.AddCatalogExporter(ref post);
            Assert.That(post.Single(), Is.TypeOf<TmpFontRepairExporter>());
        }
        finally
        {
            (AssetTypeFilterPatch.Name, AssetTypeFilterPatch.Collection, AssetTypeFilterPatch.PathPattern, AssetTypeFilterPatch.PathId) = old;
        }
    }

    [Test]
    public void RejectsClearingWorkingDirectory()
    {
        Assert.That(Program.ValidateOutputDirectory(Assets, Environment.CurrentDirectory, out _), Is.False);
    }

    [Test]
    public void ReverseReferencesAndCycles()
    {
        var bundle = new GameBundle();
        var assets = bundle.AddNewProcessedCollection("Test", new UnityVersion(6000, 3));
        var parent = assets.CreateTransform();
        var child = assets.CreateTransform();
        child.Father_C4P = parent;
        parent.Children_C4.AddNew().SetAsset(assets, child);
        Assert.That(DependencyIndex.References(bundle, child, true), Does.Contain(parent));
        Assert.That(DependencyIndex.References(bundle, parent, false), Does.Contain(child));
        Assert.That(DependencyIndex.Expand([parent]).Count(), Is.EqualTo(2));
    }

    [Test]
    public void RecoversDetachedHierarchyAndPropertyButKeepsUnknownBindings()
    {
        var bundle = new GameBundle();
        var assets = bundle.AddNewProcessedCollection("Test", new UnityVersion(6000, 3));
        var parent = assets.CreateTransform();
        var child = assets.CreateTransform();
        parent.GameObject_C4P = assets.CreateGameObject();
        parent.GameObject_C4P.Name = "Root";
        child.GameObject_C4P = assets.CreateGameObject();
        child.GameObject_C4P.Name = "骨";
        child.Father_C4P = parent;
        var clip = (IAnimationClip)assets.CreateAsset(74, AssetFactory.Create)!;
        var curve = clip.FloatCurves_C74.AddNew();
        curve.Path = $"path_0x{Crc32Algorithm.HashUTF8("Root/骨"):X}_missing";
        curve.Attribute = $"missed_0x{Crc32Algorithm.HashUTF8("m_IsActive"):X}_missing";
        curve.ClassID = 1;
        var unknown = clip.PositionCurves_C74.AddNew();
        unknown.Path = "path_0x1234_missing";
        Assert.That(AnimationBindingPatch.Repair(bundle), Is.EqualTo(2));
        Assert.That(curve.Path.String, Is.EqualTo("Root/骨"));
        Assert.That(curve.Attribute.String, Is.EqualTo("m_IsActive"));
        Assert.That(unknown.Path.String, Is.EqualTo("path_0x1234_missing"));
    }
}
