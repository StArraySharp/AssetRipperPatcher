using AssetRipper.Assets.Bundles;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Miscellaneous;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipper.IO.Files;
using AssetRipper.Primitives;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipperPatcher.Fonts;
using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class SystemFontExportTests
{
    [TestCase("TIMES", "Times New Roman")]
    [TestCase("COMIC", "Comic Sans MS")]
    [TestCase("COMICI", "Comic Sans MS")]
    [TestCase("COMICZ", "Comic Sans MS")]
    [TestCase("COUR", "Courier New")]
    [TestCase("GEORGIA", "Georgia")]
    [TestCase("IMPACT", "Impact")]
    public void ExportsWindowsFontAsTrueType(string name, string family)
    {
        string? source = SystemFontResolver.Resolve([name, family], 0);
        if (source is null) Assert.Ignore($"Windows font {name} is required for this test.");
        var bundle = new GameBundle();
        var version = new UnityVersion(6000, 3);
        var assets = bundle.AddNewProcessedCollection("Fonts", version);
        var font = assets.CreateFont();
        font.Name = name;
        font.FontNames.Add(family);
        font.MainAsset = font;
        var material = assets.CreateMaterial();
        material.Name = "Font Material";
        material.MainAsset = font;
        font.DefaultMaterialP = material;
        var texture = assets.CreateTexture2D();
        texture.Name = "Font Texture";
        texture.MainAsset = font;
        font.TextureP = texture;
        var exporter = new FontAssetExporter();
        SystemFontExportPatch.RestoreSystemFont(font);
        Assert.That(exporter.TryCreateCollection(font, out var collection), Is.True);
        Assert.That(collection, Is.TypeOf<FontAssetExportCollection>());

        string root = Path.Join(Path.GetTempPath(), "SystemFontExport-" + Guid.NewGuid().ToString("N"));
        try
        {
            FullConfiguration settings = new();
            settings.SetProjectSettings(version);
            var container = new ProjectAssetContainer(new ProjectExporter(settings, new BaseManager(_ => { })),
                settings, bundle.FetchAssets(), [collection!]);
            MetaPtr pointer = container.CreateExportPointer(font);
            MetaPtr materialPointer = container.CreateExportPointer(material);
            MetaPtr texturePointer = container.CreateExportPointer(texture);
            container.CurrentCollection = collection!;
            Assert.That(collection!.Export(container, root, LocalFileSystem.Instance), Is.True);
            string output = Directory.GetFiles(root, name + ".ttf", SearchOption.AllDirectories).Single();
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllBytes(output), Is.EqualTo(File.ReadAllBytes(source!)));
                Assert.That(File.ReadAllText(output + ".meta"), Does.Contain("TrueTypeFontImporter:"));
                Assert.That(File.ReadAllText(output + ".meta"), Does.Contain(pointer.GUID.ToString()));
                Assert.That(pointer.FileID, Is.EqualTo(12800000));
                Assert.That(pointer.AssetType, Is.EqualTo(AssetType.Meta));
                Assert.That(materialPointer.GUID, Is.EqualTo(pointer.GUID));
                Assert.That(materialPointer.FileID, Is.EqualTo(2100000));
                Assert.That(texturePointer.GUID, Is.EqualTo(pointer.GUID));
                Assert.That(texturePointer.FileID, Is.EqualTo(2800000));
                Assert.That(font.FontData, Is.EqualTo(File.ReadAllBytes(source!)));
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public void ResolvesFamilyWithRequestedStyle()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("Windows font registry is required for this test.");
        string? path = SystemFontResolver.Resolve(["Arial"], 1);
        Assert.That(Path.GetFileName(path), Is.EqualTo("arialbd.ttf").IgnoreCase);
    }

    [Test]
    public void KeepsEmbeddedFontData()
    {
        var assets = new GameBundle().AddNewProcessedCollection("Fonts", new UnityVersion(6000, 3));
        var font = assets.CreateFont();
        font.MainAsset = font;
        font.Name = "TIMES";
        byte[] embedded = [0, 1, 0, 0];
        font.FontData = embedded;

        SystemFontExportPatch.RestoreSystemFont(font);

        Assert.That(font.FontData, Is.SameAs(embedded));
    }

    [Test]
    public void KeepsUnresolvedFontDataEmpty()
    {
        var assets = new GameBundle().AddNewProcessedCollection("Fonts", new UnityVersion(6000, 3));
        var font = assets.CreateFont();
        font.MainAsset = font;
        font.Name = "AssetRipperPatcher-Missing-Font-" + Guid.NewGuid().ToString("N");

        SystemFontExportPatch.RestoreSystemFont(font);

        Assert.That(font.FontData, Is.Empty);
    }
}
