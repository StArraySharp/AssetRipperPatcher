using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class AdofaiScriptFolderTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "arp-adofai-scripts-" + Guid.NewGuid().ToString("N"));
    private string Parent => Path.Combine(root, "Assets", "Scripts", "Assembly-CSharp", "ADOFAI");

    [Test]
    public void RenamesFolderAfterExportAndPreservesScriptsAndMetadata()
    {
        string source = Path.Combine(Parent, "Editor");
        Directory.CreateDirectory(Path.Combine(source, "Nested"));
        const string script = "namespace ADOFAI.Editor { public class Example {} }";
        const string meta = "fileFormatVersion: 2\nguid: 0123456789abcdef0123456789abcdef\n";
        File.WriteAllText(Path.Combine(source, "Nested", "Example.cs"), script);
        File.WriteAllText(Path.Combine(source, "Nested", "Example.cs.meta"), meta);
        File.WriteAllText(source + ".meta", meta);

        AdofaiScriptFolderPatch.RenameEditorFolder(root, true);
        AdofaiScriptFolderPatch.RenameEditorFolder(root, true);

        string target = Path.Combine(Parent, "RuntimeEditor");
        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(source), Is.False);
            Assert.That(File.Exists(source + ".meta"), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(target, "Nested", "Example.cs")), Is.EqualTo(script));
            Assert.That(File.ReadAllText(Path.Combine(target, "Nested", "Example.cs.meta")), Is.EqualTo(meta));
            Assert.That(File.ReadAllText(target + ".meta"), Is.EqualTo(meta));
            Assert.That(Directory.Exists(Path.Combine(Parent, "RuntimeEditor_1")), Is.False);
        });
    }

    [Test]
    public void SelectsUnusedNameWhenDestinationAlreadyExists()
    {
        Directory.CreateDirectory(Path.Combine(Parent, "Editor"));
        Directory.CreateDirectory(Path.Combine(Parent, "RuntimeEditor"));
        File.WriteAllText(Path.Combine(Parent, "RuntimeEditor", "Existing.cs"), "existing");
        File.WriteAllText(Path.Combine(Parent, "RuntimeEditor_1.meta"), "existing metadata");

        AdofaiScriptFolderPatch.RenameEditorFolder(root, true);

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(Path.Combine(Parent, "RuntimeEditor_2")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(Parent, "RuntimeEditor", "Existing.cs")), Is.EqualTo("existing"));
            Assert.That(File.ReadAllText(Path.Combine(Parent, "RuntimeEditor_1.meta")), Is.EqualTo("existing metadata"));
        });
    }

    [Test]
    public void LeavesFailedExportsAndOtherEditorDirectoriesAlone()
    {
        string source = Path.Combine(Parent, "Editor");
        string other = Path.Combine(root, "Assets", "Editor");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(other);

        AdofaiScriptFolderPatch.RenameEditorFolder(root, false);
        Assert.That(Directory.Exists(source), Is.True);
        AdofaiScriptFolderPatch.RenameEditorFolder(root, true);
        Assert.That(Directory.Exists(other), Is.True);
        AdofaiScriptFolderPatch.RenameEditorFolder(Path.Combine(root, "Missing"), true);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
