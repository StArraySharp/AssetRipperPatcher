using System.Text.Json;
using AssetRipper.IO.Files;
using AssetRipperPatcher.Addressables;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

[NonParallelizable]
public class AddressableRebuildTests
{
    private const string Original = "a1234567890123456789012345678901";

    [Test]
    public void UsesPrimaryKeyAndOwningBundleAndRecoversLabels()
    {
        CatalogLocation asset = new(0, "Neo Cosmos/buildCommit", @"Assets\DLCs\buildCommit\Neo Cosmos.txt",
            "BundledAssetProvider", null, [2, 1, 3]);
        foreach (var key in new[] { Original, "Extra", "Extra", "Neo Cosmos/buildCommit", "A[Sprite]" })
            asset.Keys.Add(new("System.String", key));
        asset.Keys.Add(new("System.Int32", "45"));
        var result = AddressableRebuild.BuildEntries(new("Binary", null, [
            asset, Bundle(1, @"{Root}\neocosmos_assets_all_" + Original + ".bundle?cache=1"),
            Bundle(2, "000_monoscripts.bundle"), Bundle(3, "000_other.bundle")
        ])).Single();

        Assert.That(result.Group, Is.EqualTo("neocosmos_assets"));
        Assert.That(result.Address, Is.EqualTo("Neo Cosmos/buildCommit"));
        Assert.That(result.Path, Is.EqualTo("Assets/DLCs/buildCommit/Neo Cosmos.txt"));
        Assert.That(result.Labels, Is.EqualTo(new[] { "Extra" }));
        Assert.That(result.OriginalGuid, Is.EqualTo(Original));

        static CatalogLocation Bundle(uint id, string path) =>
            new(id, path, path, "Unity.AssetBundleProvider", null, []);
    }

    [Test]
    public void SkipsTraversalAndUnresolvableLocations()
    {
        CatalogLocation invalid = new(1, "bad", "Assets/../Outside.txt", "", null, []);
        invalid.Keys.Add(new("System.String", Original));
        CatalogLocation byGuid = new(2, "kept", "{Root}/external.txt", "", null, []);
        byGuid.Keys.Add(new("System.String", Original));
        var entry = AddressableRebuild.BuildEntries(new("test", null, [
            invalid, byGuid, new(3, "missing", "unknown", "", null, []),
            new(4, null, "Assets/test.txt", "", null, [])
        ])).Single();
        Assert.That(entry.Path, Is.Empty);
        Assert.That(entry.OriginalGuid, Is.EqualTo(Original));
        Assert.That(entry.Group, Is.EqualTo("Recovered Addressables"));
    }

    [TestCase("--no-rebuild-addressables", false)]
    [TestCase("--rebuild-addressables", true)]
    public void CommandLineOverridesSavedSetting(string option, bool enabled)
    {
        var before = (AppState.RebuildAddressables, AppState.RebuildAddressablesFromCommandLine);
        try
        {
            AppState.RebuildAddressables = !enabled;
            AppState.RebuildAddressablesFromCommandLine = false;
            var positional = CommandLineOptions.Apply(["game", option, "export"]);
            Assert.That(positional, Is.EqualTo(new[] { "game", "export" }));
            Assert.That(AppState.RebuildAddressables, Is.EqualTo(enabled));
            Assert.That(AppState.RebuildAddressablesFromCommandLine, Is.True);
        }
        finally
        {
            (AppState.RebuildAddressables, AppState.RebuildAddressablesFromCommandLine) = before;
        }
    }

    [TestCase(true, null)]
    [TestCase(true, "2.3.0")]
    [TestCase(false, null)]
    public void EmitsEditorToolOnlyWithEntriesAndPreservesPackageVersions(bool unity6, string? version)
    {
        string project = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string folder = Path.Join(project, "Assets", "Editor", "AssetRipperAddressables");
            var files = LocalFileSystem.Instance;
            AddressableRebuild.Write(files, project, [], unity6);
            Assert.That(Directory.Exists(folder), Is.False);
            Directory.CreateDirectory(Path.Join(project, "Packages"));
            var manifest = Path.Join(project, "Packages", "manifest.json");
            var dependencies = new Dictionary<string, string> { ["other"] = "1" };
            const string package = "com.unity.addressables";
            if (version != null) dependencies[package] = version;
            File.WriteAllText(manifest, JsonSerializer.Serialize(new { dependencies }));
            AddressableRebuild.Entry row = new("Assets/Scene.unity", "Level", "Scenes", ["Test"], Original);
            AddressableRebuild.Write(files, project, [row, row], unity6);

            using var data = JsonDocument.Parse(File.ReadAllText(Path.Join(folder, "entries.json")));
            var rows = data.RootElement.GetProperty("entries");
            Assert.That(rows.GetArrayLength(), Is.EqualTo(1));
            Assert.That(rows[0].GetProperty("address").GetString(), Is.EqualTo("Level"));
            Assert.That(File.ReadAllText(Path.Join(folder, "RebuildAddressables.cs")), Does.Contain("[MenuItem(Menu)]"));
            Assert.That(Directory.GetFiles(folder, "*.meta"), Has.Length.EqualTo(3));
            using var json = JsonDocument.Parse(File.ReadAllText(manifest));
            var deps = json.RootElement.GetProperty("dependencies");
            Assert.That(deps.GetProperty("other").GetString(), Is.EqualTo("1"));
            Assert.That(deps.TryGetProperty(package, out var saved), Is.EqualTo(unity6 || version != null));
            if (version != null) Assert.That(saved.GetString(), Is.EqualTo(version));
        }
        finally
        {
            Directory.Delete(project, true);
        }
    }
}
