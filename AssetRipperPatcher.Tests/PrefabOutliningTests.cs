using AssetRipper.Assets.Bundles;
using AssetRipper.Assets.Collections;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipper.Primitives;
using AssetRipper.Processing;
using AssetRipper.Processing.Prefabs;
using AssetRipper.SourceGenerated;
using AssetRipper.SourceGenerated.Classes.ClassID_1;
using AssetRipper.SourceGenerated.Classes.ClassID_4;
using AssetRipper.SourceGenerated.Classes.ClassID_137;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class PrefabOutliningTests
{
    [Test]
    public void RebuildsRepeatedSubtreesAndPreservesTheirReferencesAndPlacement()
    {
        GameData data = CreateGame();
        ProcessedAssetCollection level = AddScene(data, "Level");
        var (parent, parentTransform) = AddObject(level, "Parent");
        var (first, firstTransform) = AddObject(level, "Prop", parentTransform);
        var (second, secondTransform) = AddObject(level, "Prop (1)", parentTransform);
        var (_, firstChild) = AddObject(level, "Bone", firstTransform);
        var (_, secondChild) = AddObject(level, "Bone", secondTransform);
        var firstRenderer = level.CreateSkinnedMeshRenderer();
        firstRenderer.GameObject_C2P = first;
        firstRenderer.RootBoneP = firstChild;
        first.AddComponent(ClassIDType.SkinnedMeshRenderer, firstRenderer);
        var secondRenderer = level.CreateSkinnedMeshRenderer();
        secondRenderer.GameObject_C2P = second;
        secondRenderer.RootBoneP = secondChild;
        second.AddComponent(ClassIDType.SkinnedMeshRenderer, secondRenderer);
        secondTransform.LocalPosition_C4.X = 12.5f;
        secondTransform.RootOrder_C4 = 1;

        var outsideRenderer = level.CreateSkinnedMeshRenderer();
        outsideRenderer.GameObject_C2P = parent;
        outsideRenderer.RootBoneP = secondChild;
        parent.AddComponent(ClassIDType.SkinnedMeshRenderer, outsideRenderer);

        new PrefabProcessor().Process(data);
        PrefabOutliner.Process(data);

        var scene = (SceneHierarchyObject)parent.MainAsset!;
        PrefabHierarchyObject prefab = data.GameBundle.FetchAssets().OfType<PrefabHierarchyObject>().Single();
        var clonedRenderer = prefab.Root.GetComponent<ISkinnedMeshRenderer>();
        Assert.Multiple(() =>
        {
            Assert.That(scene.PrefabInstances, Has.Count.EqualTo(2));
            Assert.That(prefab.Root.Name.String, Is.EqualTo("Prop"));
            Assert.That(prefab.Root.GetTransform().Father_C4P, Is.Null);
            Assert.That(clonedRenderer.RootBoneP, Is.SameAs(prefab.Root.GetChildren().Single().GetTransform()));
            Assert.That(outsideRenderer.RootBoneP, Is.SameAs(secondChild));
            Assert.That(secondChild.IsStripped(), Is.True);
            Assert.That(secondRenderer.CorrespondingSourceObject_C18P, Is.SameAs(clonedRenderer));
        });

        var instance = second.PrefabInstance_C18P!;
        var overrides = instance.Modification.Modifications.ToDictionary(modification => modification.PropertyPath.String);
        Assert.Multiple(() =>
        {
            Assert.That(instance.SourcePrefabP, Is.SameAs(prefab.Prefab));
            Assert.That(instance.Modification.TransformParent.TryGetAsset(instance.Collection, out var actualParent)
                && actualParent == parentTransform, Is.True);
            Assert.That(overrides["m_Name"].Value.String, Is.EqualTo("Prop (1)"));
            Assert.That(overrides["m_LocalPosition.x"].Value.String, Is.EqualTo("12.5"));
            Assert.That(overrides["m_RootOrder"].Value.String, Is.EqualTo("1"));
        });
    }

    [Test]
    public void ReusesExistingPrefabAcrossScenesAndKeepsSceneRootOrder()
    {
        GameData data = CreateGame(new UnityVersion(6000, 0));
        var prefabAssets = data.AddNewProcessedCollection("Existing asset");
        var (source, _) = AddObject(prefabAssets, "Prop");
        ProcessedAssetCollection level1 = AddScene(data, "Level1");
        ProcessedAssetCollection level2 = AddScene(data, "Level2");
        var (_, unrelated) = AddObject(level1, "Unrelated");
        var (first, firstTransform) = AddObject(level1, "Prop (Clone)");
        var (second, _) = AddObject(level2, "Prop");
        var sceneRoots = level1.CreateSceneRoots();
        sceneRoots.RootsP.Add(unrelated);
        sceneRoots.RootsP.Add(firstTransform);

        new PrefabProcessor().Process(data);
        PrefabOutliner.Process(data);

        var prefab = data.GameBundle.FetchAssets().OfType<PrefabHierarchyObject>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(prefab.Root, Is.SameAs(source));
            Assert.That(first.PrefabInstance_C18P?.SourcePrefabP, Is.SameAs(prefab.Prefab));
            Assert.That(second.PrefabInstance_C18P?.SourcePrefabP, Is.SameAs(prefab.Prefab));
            Assert.That(sceneRoots.RootsP[0], Is.SameAs(unrelated));
            Assert.That(sceneRoots.RootsP[1], Is.SameAs(first.PrefabInstance_C18P));
        });
    }

    [Test]
    public void LeavesDifferentComponentDataAndSceneOnlyDependenciesInline()
    {
        GameData data = CreateGame();
        ProcessedAssetCollection level = AddScene(data, "Level");
        var (_, externalBone) = AddObject(level, "External Bone");
        for (int i = 0; i < 2; i++)
        {
            var (colliderObject, _) = AddObject(level, "Collider");
            var collider = level.CreateBoxCollider();
            collider.GameObject_C2P = colliderObject;
            collider.Size.X = i + 1;
            colliderObject.AddComponent(ClassIDType.BoxCollider, collider);

            var (rendererObject, _) = AddObject(level, "Renderer");
            var renderer = level.CreateSkinnedMeshRenderer();
            renderer.GameObject_C2P = rendererObject;
            renderer.RootBoneP = externalBone;
            rendererObject.AddComponent(ClassIDType.SkinnedMeshRenderer, renderer);
        }

        new PrefabProcessor().Process(data);
        PrefabOutliner.Process(data);

        var scene = data.GameBundle.FetchAssets().OfType<SceneHierarchyObject>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(scene.PrefabInstances, Is.Empty);
            Assert.That(scene.StrippedAssets, Is.Empty);
            Assert.That(data.GameBundle.FetchAssets().OfType<PrefabHierarchyObject>(), Is.Empty);
        });
    }

    private static GameData CreateGame(UnityVersion? version = null) =>
        new(new GameBundle(), version ?? new UnityVersion(2022, 3), new BaseManager(_ => { }), null);

    private static ProcessedAssetCollection AddScene(GameData data, string name)
    {
        ProcessedAssetCollection collection = data.AddNewProcessedCollection(name);
        SceneDefinition.FromName(name).AddCollection(collection);
        return collection;
    }

    private static (IGameObject, ITransform) AddObject(ProcessedAssetCollection collection, string name, ITransform? parent = null)
    {
        IGameObject gameObject = collection.CreateGameObject();
        gameObject.Name = name;
        ITransform transform = collection.CreateTransform();
        transform.InitializeDefault();
        transform.GameObject_C4P = gameObject;
        gameObject.AddComponent(ClassIDType.Transform, transform);
        if (parent is not null)
        {
            transform.Father_C4P = parent;
            parent.Children_C4P.Add(transform);
        }
        return (gameObject, transform);
    }
}
