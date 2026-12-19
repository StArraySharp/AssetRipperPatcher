using System.Text.Json;
using AssetRipper.Assets.Bundles;
using AssetRipper.Primitives;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipperPatcher.Api;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class SelectedAssetExportTests
{
    [Test]
    public void FullPathIdSurvivesBrowserStringAndCollectionIsPartOfIdentity()
    {
        const string body = """
            {"assets":[{"collectionPath":"A","pathId":"9223372036854775807"},
                       {"collectionPath":"B","pathId":"9223372036854775807"},
                       {"collectionPath":"A","pathId":"-9223372036854775808"}],
             "outputPath":"out","format":"json","catalogVersion":42}
            """;
        var request = JsonSerializer.Deserialize<SelectedExportRequest>(body, JsonSerializerOptions.Web)!;
        Assert.That(request.Assets.Distinct().Count(), Is.EqualTo(3));
        Assert.That(request.Assets[0].PathId, Is.EqualTo(long.MaxValue));
        Assert.That(request.Assets[2].PathId, Is.EqualTo(long.MinValue));
    }

    [Test]
    public void AutomaticExportKeepsBytesInsideTargetAndDoesNotOverwrite()
    {
        var assets = new GameBundle().AddNewProcessedCollection("Test", new UnityVersion(6000, 3));
        var font = assets.CreateFont();
        font.Name = "../Folder/Example.ttf";
        font.FontData = [0, 1, 0, 0, 5];
        var dir = Directory.CreateTempSubdirectory("arp-selected-");
        try
        {
            string first = SelectedAssetExporter.Write(font, "auto", dir.FullName);
            font.FontData = [0, 1, 0, 0, 8];
            string second = SelectedAssetExporter.Write(font, "font", dir.FullName);
            Assert.That(Path.GetDirectoryName(Path.GetFullPath(first)), Is.EqualTo(dir.FullName));
            Assert.That(Path.GetExtension(first), Is.EqualTo(".ttf"));
            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(File.ReadAllBytes(first)[4], Is.EqualTo(5));
            Assert.That(File.ReadAllBytes(second)[4], Is.EqualTo(8));
            Assert.Throws<InvalidDataException>(() => SelectedAssetExporter.Write(font, "wav", dir.FullName));
            Assert.That(dir.GetFiles(), Has.Length.EqualTo(2));
        }
        finally { dir.Delete(true); }
    }

    [Test]
    public void SerializedFormatsAreAvailableForMaterials()
    {
        var assets = new GameBundle().AddNewProcessedCollection("Test", new UnityVersion(6000, 3));
        var material = assets.CreateMaterial();
        material.Name = "Sample";
        Assert.That(SelectedAssetExporter.Formats(material), Is.EqualTo(new[] { "json", "yaml" }));
        var dir = Directory.CreateTempSubdirectory("arp-selected-");
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(SelectedAssetExporter.Write(material, "json", dir.FullName)));
            Assert.That(json.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Object));
            Assert.That(File.ReadAllText(SelectedAssetExporter.Write(material, "yaml", dir.FullName)), Does.Contain("Material:"));
        }
        finally { dir.Delete(true); }
    }
}
