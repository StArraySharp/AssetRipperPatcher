using AssetRipper.Assets;
using AssetRipper.Assets.Bundles;
using AssetRipper.Assets.Collections;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Miscellaneous;
using AssetRipper.Export.UnityProjects.Project;
using AssetRipper.Export.UnityProjects.Textures;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipper.IO.Files;
using AssetRipper.IO.Files.ResourceFiles;
using AssetRipper.Primitives;
using AssetRipper.Processing;
using AssetRipper.Processing.Textures;
using AssetRipper.SourceGenerated.Classes.ClassID_21;
using AssetRipper.SourceGenerated.Classes.ClassID_28;
using AssetRipper.SourceGenerated.Classes.ClassID_213;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class AssetDeduplicationTests
{
    private static readonly UnityVersion Version = new(2022, 3);

    [Test]
    public void MergesDependenciesAcrossUnityPatchesAndPreservesDifferentTextures()
    {
        GameData data = CreateGame();
        var firstVersion = new UnityVersion(2022, 3, 10, UnityVersionType.Final, 1);
        var secondVersion = new UnityVersion(2022, 3, 25, UnityVersionType.Final, 1);
        ProcessedAssetCollection first = data.GameBundle.AddNewProcessedCollection("First", firstVersion);
        ProcessedAssetCollection second = data.GameBundle.AddNewProcessedCollection("Second", secondVersion);
        ProcessedAssetCollection third = data.GameBundle.AddNewProcessedCollection("Third", secondVersion);
        ITexture2D texture = AddTexture(first, [1, 2, 3, 4]);
        ITexture2D duplicate = AddTexture(second, [1, 2, 3, 4]);
        ITexture2D different = AddTexture(third, [1, 2, 3, 5]);
        IMaterial firstMaterial = AddMaterial(first, texture);
        IMaterial duplicateMaterial = AddMaterial(second, duplicate);
        IMaterial differentMaterial = AddMaterial(third, different);

        var exporter = new DefaultYamlExporter();
        List<IExportCollection> collections =
        [
            new AssetExportCollection<IMaterial>(exporter, firstMaterial),
            new AssetExportCollection<IMaterial>(exporter, duplicateMaterial),
            new AssetExportCollection<IMaterial>(exporter, differentMaterial),
            new AssetExportCollection<ITexture2D>(exporter, texture),
            new AssetExportCollection<ITexture2D>(exporter, duplicate),
            new AssetExportCollection<ITexture2D>(exporter, different),
        ];
        AssetDeduplicator.Merge(collections);
        ProjectAssetContainer container = CreateContainer(data, collections);

        Assert.Multiple(() =>
        {
            Assert.That(collections.Select(collection => collection.Exportable), Is.EqualTo(new[] { true, false, true, true, false, true }));
            Assert.That(container.CreateExportPointer(duplicateMaterial), Is.EqualTo(container.CreateExportPointer(firstMaterial)));
            Assert.That(container.CreateExportPointer(differentMaterial), Is.Not.EqualTo(container.CreateExportPointer(firstMaterial)));
            Assert.That(container.CreateExportPointer(duplicate), Is.EqualTo(container.CreateExportPointer(texture)));
        });
    }

    [Test]
    public void MergesMaterialsThatResolveToTheSameBuiltInShader()
    {
        GameData data = CreateGame();
        var assets = data.AddNewProcessedCollection("Materials");
        var firstShader = assets.CreateShader();
        var secondShader = assets.CreateShader();
        var otherShader = assets.CreateShader();
        var firstMaterial = assets.CreateMaterial();
        var secondMaterial = assets.CreateMaterial();
        var otherMaterial = assets.CreateMaterial();
        firstMaterial.Name = secondMaterial.Name = otherMaterial.Name = "Material";
        firstMaterial.Shader_C21P = firstShader;
        secondMaterial.Shader_C21P = secondShader;
        otherMaterial.Shader_C21P = otherShader;

        UnityGuid guid = UnityGuid.Parse("0000000000000000f000000000000000");
        var secondRedirect = new RedirectExportCollection();
        secondRedirect.Add(secondShader, 100, guid, AssetType.Internal);
        var exporter = new DefaultYamlExporter();
        List<IExportCollection> collections =
        [
            new AssetExportCollection<IMaterial>(exporter, firstMaterial),
            new AssetExportCollection<IMaterial>(exporter, secondMaterial),
            new AssetExportCollection<IMaterial>(exporter, otherMaterial),
            new SingleRedirectExportCollection(firstShader, 100, guid, AssetType.Internal),
            secondRedirect,
            new SingleRedirectExportCollection(otherShader, 101, guid, AssetType.Internal),
        ];

        AssetDeduplicator.Merge(collections);
        ProjectAssetContainer container = CreateContainer(data, collections);

        Assert.Multiple(() =>
        {
            Assert.That(collections[1].Exportable, Is.False);
            Assert.That(collections[2].Exportable, Is.True);
            Assert.That(container.CreateExportPointer(secondMaterial), Is.EqualTo(container.CreateExportPointer(firstMaterial)));
        });
    }

    [Test]
    public void RedirectsFontAndItsGeneratedMaterialTogether()
    {
        GameData data = CreateGame();
        var first = data.AddNewProcessedCollection("First");
        var second = data.AddNewProcessedCollection("Second");
        var firstFont = first.CreateFont();
        var secondFont = second.CreateFont();
        firstFont.Name = secondFont.Name = "Font";
        firstFont.FontData = secondFont.FontData = [1, 2, 3, 4];
        var firstMaterial = first.CreateMaterial();
        var secondMaterial = second.CreateMaterial();
        firstMaterial.Name = secondMaterial.Name = "Font Material";
        firstMaterial.MainAsset = firstFont;
        secondMaterial.MainAsset = secondFont;
        firstFont.DefaultMaterialP = firstMaterial;
        secondFont.DefaultMaterialP = secondMaterial;
        var exporter = new FontAssetExporter();
        List<IExportCollection> collections =
        [
            new FontAssetExportCollection(exporter, firstFont),
            new FontAssetExportCollection(exporter, secondFont),
        ];

        AssetDeduplicator.Merge(collections);
        ProjectAssetContainer container = CreateContainer(data, collections);

        Assert.Multiple(() =>
        {
            Assert.That(collections[1].Exportable, Is.False);
            Assert.That(container.CreateExportPointer(secondFont), Is.EqualTo(container.CreateExportPointer(firstFont)));
            Assert.That(container.CreateExportPointer(secondMaterial), Is.EqualTo(container.CreateExportPointer(firstMaterial)));
        });
    }

    [Test]
    public void ComparesStreamContentsAcrossFilesAndRejectsUnreadablePayloads()
    {
        GameData data = CreateGame();
        ProcessedAssetCollection collection = data.AddNewProcessedCollection("Textures");
        using ResourceFile firstFile = new([0, 1, 2, 3, 4, 8, 8, 8, 8], "first.resS", "first.resS");
        using ResourceFile secondFile = new([1, 2, 3, 4], "second.resS", "second.resS");
        data.GameBundle.AddResource(firstFile);
        data.GameBundle.AddResource(secondFile);
        firstFile.Stream.Position = 2;
        ITexture2D AddStreamed(string path, ulong offset)
        {
            ITexture2D texture = AddTexture(collection, []);
            texture.StreamData_C28!.SetValues(path, offset, 4);
            return texture;
        }

        ITexture2D first = AddStreamed("first.resS", 1);
        ITexture2D duplicate = AddStreamed("second.resS", 0);
        ITexture2D different = AddStreamed("first.resS", 5);
        ITexture2D missing = AddStreamed("missing.resS", 0);
        ITexture2D alsoMissing = AddStreamed("missing.resS", 0);
        ITexture2D truncated = AddStreamed("first.resS", 7);
        var exporter = new YamlStreamedAssetExporter();
        List<IExportCollection> collections = new[] { first, duplicate, different, missing, alsoMissing, truncated }
            .Select(texture => (IExportCollection)new YamlStreamedAssetExportCollection(exporter, texture)).ToList();

        AssetDeduplicator.Merge(collections);

        Assert.Multiple(() =>
        {
            Assert.That(collections.Select(item => item.Exportable), Is.EqualTo(new[] { true, false, true, true, true, true }));
            Assert.That(firstFile.Stream.Position, Is.EqualTo(2));
            Assert.That(duplicate.StreamData_C28!.Path.String, Is.EqualTo("second.resS"));
        });
    }

    [Test]
    public void RedirectsNativeTextureAndEachSpriteToTheRetainedImporter()
    {
        GameData data = CreateGame();
        ProcessedAssetCollection first = data.AddNewProcessedCollection("First");
        ProcessedAssetCollection second = data.AddNewProcessedCollection("Second");
        ProcessedAssetCollection third = data.AddNewProcessedCollection("Third");
        ITexture2D firstTexture = AddTexture(first, [1, 2, 3, 4]);
        ITexture2D secondTexture = AddTexture(second, [1, 2, 3, 4]);
        ITexture2D thirdTexture = AddTexture(third, [1, 2, 3, 4]);
        ISprite firstSprite = AddSprite(firstTexture, "Icon", 100);
        ISprite secondSprite = AddSprite(secondTexture, "Icon", 100);
        ISprite differentSprite = AddSprite(thirdTexture, "Icon", 200);
        ISprite firstBadge = AddSprite(firstTexture, "Badge", 100);
        ISprite secondBadge = AddSprite(secondTexture, "Badge", 100);
        AddSprite(thirdTexture, "Badge", 100);
        new SpriteProcessor().Process(data);
        var exporter = new TextureAssetExporter(new FullConfiguration());
        List<IExportCollection> collections = new[] { firstTexture, secondTexture, thirdTexture }
            .Select(texture => (IExportCollection)new TextureExportCollection(
                exporter, (SpriteInformationObject)texture.MainAsset!, exportSprites: true)).ToList();

        AssetDeduplicator.Merge(collections);
        ProjectAssetContainer container = CreateContainer(data, collections);
        MetaPtr sprite = container.CreateExportPointer(firstSprite);

        Assert.Multiple(() =>
        {
            Assert.That(collections.Select(item => item.Exportable), Is.EqualTo(new[] { true, false, true }));
            Assert.That(sprite.AssetType, Is.EqualTo(AssetType.Meta));
            Assert.That(sprite.FileID, Is.Not.Zero);
            Assert.That(container.CreateExportPointer(secondSprite), Is.EqualTo(sprite));
            Assert.That(container.CreateExportPointer(secondBadge), Is.EqualTo(container.CreateExportPointer(firstBadge)));
            Assert.That(container.GetExportID(secondBadge), Is.Not.EqualTo(sprite.FileID));
            Assert.That(container.CreateExportPointer(secondTexture), Is.EqualTo(container.CreateExportPointer(firstTexture)));
            Assert.That(container.CreateExportPointer(differentSprite).GUID, Is.Not.EqualTo(sprite.GUID));
            container.CurrentCollection = collections[0];
            Assert.That(container.CreateExportPointer(secondSprite), Is.EqualTo(new MetaPtr(sprite.FileID)));
        });
    }

    [Test]
    public void PreservesLookupPathsAndWritableRenderTextures()
    {
        GameData data = CreateGame();
        ProcessedAssetCollection collection = data.AddNewProcessedCollection("Data");
        ITexture2D first = AddTexture(collection, [1, 2, 3, 4]);
        ITexture2D second = AddTexture(collection, [1, 2, 3, 4]);
        first.OriginalPath = "Assets/Resources/First/Icon.png";
        second.OriginalPath = "Assets/Resources/Second/Icon.png";
        var firstRenderTarget = collection.CreateRenderTexture();
        var secondRenderTarget = collection.CreateRenderTexture();
        firstRenderTarget.Name = secondRenderTarget.Name = "Target";
        var exporter = new DefaultYamlExporter();
        List<IExportCollection> collections = new IUnityObjectBase[] { first, second, firstRenderTarget, secondRenderTarget }
            .Select(asset => (IExportCollection)new AssetExportCollection<IUnityObjectBase>(exporter, asset)).ToList();

        AssetDeduplicator.Merge(collections);

        Assert.That(collections.All(item => item.Exportable), Is.True);
    }

    private static GameData CreateGame() => new(new GameBundle(), Version, new BaseManager(_ => { }), null);

    private static ProjectAssetContainer CreateContainer(GameData data, List<IExportCollection> collections)
    {
        FullConfiguration settings = new();
        return new(new ProjectExporter(settings, data.AssemblyManager), settings, data.GameBundle.FetchAssets(), collections);
    }

    private static ITexture2D AddTexture(ProcessedAssetCollection collection, byte[] bytes)
    {
        ITexture2D texture = collection.CreateTexture2D();
        texture.Name = "Icon";
        texture.ImageData_C28 = bytes;
        return texture;
    }

    private static IMaterial AddMaterial(ProcessedAssetCollection collection, ITexture2D texture)
    {
        IMaterial material = collection.CreateMaterial();
        material.Name = "Icon Material";
        var binding = material.SavedProperties_C21.TexEnvs_AssetDictionary_Utf8String_UnityTexEnv_5!.AddNew();
        binding.Key = "_MainTex";
        binding.Value.Texture.SetAsset(collection, texture);
        return material;
    }

    private static ISprite AddSprite(ITexture2D texture, string name, float pixelsToUnits)
    {
        ISprite sprite = ((ProcessedAssetCollection)texture.Collection).CreateSprite();
        sprite.Name = name;
        sprite.PixelsToUnits = pixelsToUnits;
        sprite.RD.Texture.SetAsset(sprite.Collection, texture);
        return sprite;
    }
}
