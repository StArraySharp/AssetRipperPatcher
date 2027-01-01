using AssetRipper.Assets;
using AssetRipper.Assets.Bundles;
using AssetRipper.Assets.Collections;
using AssetRipper.Assets.Metadata;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Import.AssetCreation;
using AssetRipper.Import.Configuration;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.Import.Structure.Assembly.TypeTrees;
using AssetRipper.IO.Endian;
using AssetRipper.IO.Files;
using AssetRipper.IO.Files.SerializedFiles;
using AssetRipper.Primitives;
using AssetRipper.Processing;
using AssetRipper.Processing.Assemblies;
using AssetRipper.Processing.Scenes;
using AssetRipper.SerializationLogic;
using AssetRipper.SourceGenerated.Classes.ClassID_114;
using AssetRipper.SourceGenerated.Extensions;
using TextureFormat = AssetRipper.SourceGenerated.Enums.TextureFormat;
using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class UpstreamCompatibilityTests
{
    private static readonly UnityVersion Version = new(6000, 3);

    [Test]
    public void Level2KeepsUpstreamMonoScriptCleanup()
    {
        FullConfiguration settings = new();
        settings.ImportSettings.ScriptContentLevel = ScriptContentLevel.Level2;
        IEnumerable<IAssetProcessor> processors = [new ObfuscationRepairProcessor(),
            new IncompleteMonoScriptInfoRemovalProcessor(), new SceneDefinitionProcessor()];

        AssemblyProcessorsPatch.SkipAssemblyProcessors(new ExportHandler(settings), ref processors);

        Assert.That(processors.Select(p => p.GetType()), Is.EqualTo(new[]
        {
            typeof(IncompleteMonoScriptInfoRemovalProcessor), typeof(SceneDefinitionProcessor)
        }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ManagedReferenceFailuresAreNotPromotedToSuccess(bool leading)
    {
        var assets = new GameBundle().AddNewProcessedCollection("Test", Version);
        var behaviour = MonoBehaviour.Create(new AssetInfo(assets, 1, 114));
        var manager = new BaseManager(_ => { });
        byte[] data = new byte[8];
        behaviour.Structure = new UnloadedStructure(behaviour, manager, data, leading);
        SerializableType type = new ScriptWithReferences();
        if (leading) type = type.WithLeadingManagedReferenceRegistry();
        var reader = new EndianSpanReader(data, EndianType.LittleEndian) { Position = 4 };
        bool success = false;

        MonoBehaviourReadPatch.KeepPartialRead(type.CreateSerializableStructure(), ref reader, behaviour, manager, ref success);

        Assert.That(success, Is.False);
        Assert.That(reader.Position, Is.EqualTo(4));
    }

    private sealed class ScriptWithReferences : SerializableType
    {
        public ScriptWithReferences() : base("Example", PrimitiveType.Complex, "Script")
        {
            Fields = [new(ManagedReferenceTypes.ManagedReference, 0, "value", false), ManagedReferenceTypes.RegistryField];
            MaxDepth = ManagedReferenceTypes.Registry.MaxDepth + 1;
        }
    }

    [Test]
    public void PlayerSettingsWithAcceptedTrailerIsNotReadAgain()
    {
        ProcessedAssetCollection assets = new(new GameBundle());
        assets.SetLayout(Version, BuildTarget.StandaloneWinPlayer, TransferInstructionFlags.SerializeGameRelease);
        AssetInfo info = new(assets, 1, 129);
        TypeTreeNodeStruct root = new("PlayerSettings", "Base", 1, default, [new("int", "value", 1, default, [])]);
        var tree = TypeTreeObject.Create(info, root, root, ITypeResolver.Null);
        tree.EditorFields["value"].AsInt32 = 42;
        IUnityObjectBase result = tree;
        string? error = null;

        TypeTreeReadPatch.RecoverFailedTree(info, [1, 0, 0, 0, 2, 0, 0, 0], Version, ref error, ref result);

        Assert.That(error, Is.Null);
        Assert.That(tree.EditorFields["value"].AsInt32, Is.EqualTo(42));
        Assert.That(tree.ReleaseFields["value"].AsInt32, Is.Zero);
    }

    [Test]
    public void PlayerSettingsThermalFallbackStillWorksAfterUpstreamFailure()
    {
        ProcessedAssetCollection assets = new(new GameBundle());
        assets.SetLayout(Version, BuildTarget.StandaloneWinPlayer, TransferInstructionFlags.SerializeGameRelease);
        AssetInfo info = new(assets, 1, 129);
        TypeTreeNodeStruct root = new("PlayerSettings", "Base", 1, default,
            [new("int", "disableDepthAndStencilBuffers", 1, default, [])]);
        var tree = TypeTreeObject.Create(info, root, root, ITypeResolver.Null);
        IUnityObjectBase result = tree;
        string? error = "Unexpected layout";
        byte[] data = [1, 0, 0, 0, 30, 0, 0, 0, 15, 0, 0, 0, 42, 0, 0, 0];

        TypeTreeReadPatch.RecoverFailedTree(info, data, Version, ref error, ref result);

        Assert.That(error, Is.Null);
        Assert.That(tree.EditorFields["disableDepthAndStencilBuffers"].AsInt32, Is.EqualTo(42));
    }

    [Test]
    public void SpritePixelsUseUnityBottomLeftOrigin()
    {
        var texture = new GameBundle().AddNewProcessedCollection("Test", Version).CreateTexture2D();
        texture.Width_C28 = 1;
        texture.Height_C28 = 2;
        texture.ImageCount_C28 = 1;
        texture.Format_C28E = TextureFormat.RGBA32;
        byte[] pixels = [255, 0, 0, 255, 0, 0, 255, 0];
        texture.ImageData_C28 = pixels;
        texture.CompleteImageSize_C28_UInt32 = (uint)pixels.Length;

        Assert.That(SpriteOutlinePatch.TryGetFullRgba32(texture, 1, 2, out var rgba), Is.True);
        Assert.That(rgba, Is.EqualTo(pixels));
    }
}
