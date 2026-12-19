using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using AssetRipper.Assets;
using AssetRipper.Assets.Bundles;
using AssetRipper.Assets.Cloning;
using AssetRipper.Assets.Collections;
using AssetRipper.Import.Logging;
using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.Primitives;
using AssetRipper.Processing;
using AssetRipper.Processing.Prefabs;
using AssetRipper.SourceGenerated;
using AssetRipper.SourceGenerated.Classes.ClassID_1;
using AssetRipper.SourceGenerated.Classes.ClassID_18;
using AssetRipper.SourceGenerated.Classes.ClassID_2;
using AssetRipper.SourceGenerated.Classes.ClassID_4;
using AssetRipper.SourceGenerated.Classes.ClassID_1001;
using AssetRipper.SourceGenerated.Classes.ClassID_114;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipper.SourceGenerated.Subclasses.PropertyModification;

namespace AssetRipperPatcher.Patches;

internal static partial class PrefabOutliner
{
    private sealed record Hierarchy(IGameObject Root, ITransform Transform, IEditorExtension[] Assets);

    [GeneratedRegex(@"(?:\s*\(Clone\)| \([0-9]+\))$")]
    private static partial Regex InstanceSuffix();

    public static void Process(GameData gameData)
    {
        if (gameData.ProjectVersion.LessThan(2018, 3))
        {
            return;
        }

        GameObjectHierarchyObject[] hierarchies = gameData.GameBundle.FetchAssets().OfType<GameObjectHierarchyObject>().ToArray();
        var candidates = hierarchies.SelectMany(hierarchy => hierarchy switch
        {
            SceneHierarchyObject scene => scene.GameObjects,
            PrefabHierarchyObject prefab => (IEnumerable<IGameObject>)[prefab.Root],
            _ => [],
        }).GroupBy(root => InstanceSuffix().Replace(root.Name.String, ""));

        // Resolved external assets must be identical. Internal references are compared by
        // their position in the hierarchy, so scene file IDs do not affect matching.
        Dictionary<IUnityObjectBase, int> externalReferences = new();
        var matches = candidates.Where(group => group.Skip(1).Any())
            .SelectMany(group => FindMatches(group, externalReferences))
            .OrderByDescending(group => group[0].Assets.Length)
            .ToArray();

        ProcessedBundle instanceBundle = new("Recovered Prefab Instances");
        ProcessedAssetCollection instances = instanceBundle.AddNewProcessedCollection("Prefab Instances", gameData.ProjectVersion);
        int recoveredCount = 0;
        int instanceCount = 0;
        foreach (Hierarchy[] group in matches)
        {
            // Larger matches claim their descendants first.
            Hierarchy[] sceneMatches = group.Where(h => h.Root.MainAsset is SceneHierarchyObject scene
                && !scene.StrippedAssets.Contains(h.Root)).ToArray();
            if (sceneMatches.Length == 0)
            {
                continue;
            }

            Hierarchy? source = group.FirstOrDefault(h => h.Root.MainAsset is PrefabHierarchyObject);
            if (source is null)
            {
                if (sceneMatches.Length < 2)
                {
                    continue;
                }

                source = CloneAsPrefab(gameData.GameBundle, sceneMatches[0]);
                if (source is null)
                {
                    continue;
                }
                recoveredCount++;
            }

            foreach (Hierarchy match in sceneMatches)
            {
                AddInstance(match, source, instances);
                instanceCount++;
            }
        }

        if (instanceCount != 0)
        {
            gameData.GameBundle.AddBundle(instanceBundle);
        }
        Logger.Info(LogCategory.Processing, $"Prefab outlining: recovered {recoveredCount} prefab(s) and linked {instanceCount} scene instance(s).");
    }

    private static IEnumerable<Hierarchy[]> FindMatches(IEnumerable<IGameObject> roots,
        Dictionary<IUnityObjectBase, int> externalReferences)
    {
        Dictionary<string, List<Hierarchy>> matches = new(StringComparer.Ordinal);
        var shapes = roots.Select(CollectHierarchy).OfType<Hierarchy>().GroupBy(GetShape);
        foreach (Hierarchy hierarchy in shapes.Where(shape => shape.Skip(1).Any()).SelectMany(shape => shape))
        {
            string? fingerprint = GetFingerprint(hierarchy, externalReferences);
            if (fingerprint is not null)
            {
                if (!matches.TryGetValue(fingerprint, out List<Hierarchy>? group))
                {
                    matches.Add(fingerprint, group = []);
                }
                group.Add(hierarchy);
            }
        }
        return matches.Values.Where(group => group.Count > 1).Select(group => group.ToArray());
    }

    private static int GetShape(Hierarchy hierarchy)
    {
        HashCode shape = new();
        foreach (IEditorExtension asset in hierarchy.Assets)
        {
            shape.Add(asset.ClassID);
            if (asset is ITransform transform)
            {
                shape.Add(transform.Children_C4.Count);
            }
        }
        return shape.ToHashCode();
    }

    private static Hierarchy? CollectHierarchy(IGameObject root)
    {
        if (root.MainAsset is not GameObjectHierarchyObject owner || !root.TryGetComponent(out ITransform? rootTransform))
        {
            return null;
        }

        ITransform? parent = rootTransform.Father_C4P;
        if (rootTransform.Father_C4.PathID != 0 &&
            (parent is null || parent.MainAsset != owner || !parent.Children_C4P.Contains(rootTransform)))
        {
            return null;
        }

        List<IEditorExtension> assets = [];
        HashSet<IEditorExtension> visited = [];
        Stack<IGameObject> pending = new();
        pending.Push(root);
        while (pending.TryPop(out IGameObject? gameObject))
        {
            if (!AddAsset(gameObject) || !gameObject.TryGetComponent(out ITransform? transform))
            {
                return null;
            }

            foreach (IComponent? component in gameObject.GetComponentAccessList())
            {
                if (component is null || component.GameObject_C2P != gameObject || !AddAsset(component))
                {
                    return null;
                }
            }

            // Push in reverse so the traversal follows Unity's sibling order.
            for (int i = transform.Children_C4.Count - 1; i >= 0; i--)
            {
                ITransform? child = transform.Children_C4P[i];
                if (child?.GameObject_C4P is not IGameObject childObject || child.Father_C4P != transform)
                {
                    return null;
                }
                pending.Push(childObject);
            }
        }
        return new(root, rootTransform, assets.ToArray());

        bool AddAsset(IEditorExtension asset)
        {
            if (asset.MainAsset != owner || !asset.Has_PrefabAsset_C18()
                || asset.PrefabAsset_C18.PathID != 0 || asset.PrefabInstance_C18.PathID != 0
                || asset.CorrespondingSourceObject_C18.PathID != 0 || owner.StrippedAssets.Contains(asset)
                || !visited.Add(asset))
            {
                return false;
            }
            assets.Add(asset);
            return true;
        }
    }

    private static string? GetFingerprint(Hierarchy hierarchy, Dictionary<IUnityObjectBase, int> externalReferences)
    {
        Dictionary<IUnityObjectBase, int> localReferences = new(hierarchy.Assets.Length);
        for (int i = 0; i < hierarchy.Assets.Length; i++)
        {
            localReferences.Add(hierarchy.Assets[i], i + 1);
        }

        using var walker = new HierarchyFingerprint(hierarchy);
        foreach (IEditorExtension asset in hierarchy.Assets)
        {
            if (asset is IMonoBehaviour behaviour &&
                (behaviour.ScriptP is null || behaviour.Structure is null
                    || behaviour.Structure is UnloadedStructure unloaded && unloaded.LoadStructure() is null))
            {
                return null;
            }
            walker.References.Clear();
            asset.WalkEditor(walker);
            foreach ((int fileId, long pathId) in walker.References)
            {
                if (pathId == 0)
                {
                    walker.VisitPrimitive(0);
                    continue;
                }
                IUnityObjectBase? target = asset.Collection.TryGetAsset(fileId, pathId);
                if (target is null)
                {
                    return null;
                }
                if (localReferences.TryGetValue(target, out int index))
                {
                    walker.VisitPrimitive(index);
                    continue;
                }
                if (target.Collection.IsScene || target.MainAsset is SceneHierarchyObject)
                {
                    // The prefab asset cannot point back into a scene.
                    return null;
                }
                if (!externalReferences.TryGetValue(target, out int externalIndex))
                {
                    externalIndex = -1 - externalReferences.Count;
                    externalReferences.Add(target, externalIndex);
                }
                walker.VisitPrimitive(externalIndex);
            }
        }
        return walker.Finish();
    }

    private sealed class HierarchyFingerprint(Hierarchy hierarchy) : AssetFingerprintWalker
    {
        public override bool EnterField(IUnityAssetBase asset, string name)
        {
            // These fields are restored through instance overrides or m_TransformParent.
            if (ReferenceEquals(asset, hierarchy.Root) && name == "m_Name" ||
                ReferenceEquals(asset, hierarchy.Transform) && name is "m_Father" or "m_RootOrder" or
                    "m_LocalPosition" or "m_LocalRotation" or "m_LocalScale" or "m_LocalEulerAnglesHint")
            {
                return false;
            }
            return base.EnterField(asset, name);
        }
    }

    private static Hierarchy? CloneAsPrefab(GameBundle gameBundle, Hierarchy source)
    {
        ProcessedBundle prefabBundle = new("Recovered Prefab: " + source.Root.Name);
        ProcessedAssetCollection collection = prefabBundle.AddNewProcessedCollection("Prefab Assets", source.Root.Collection.Version);
        Dictionary<IUnityObjectBase, IUnityObjectBase> copies = new(source.Assets.Length);
        IEditorExtension[] assets = new IEditorExtension[source.Assets.Length];
        for (int i = 0; i < source.Assets.Length; i++)
        {
            IEditorExtension original = source.Assets[i];
            IUnityObjectBase copy = collection.CreateAsset(original.ClassID, AssetFactory.Create);
            if (copy.GetType() != original.GetType() || copy is not IEditorExtension extension)
            {
                return null;
            }
            copies.Add(original, copy);
            assets[i] = extension;
        }

        var resolver = new CloneResolver(copies, source.Transform.Father_C4P);
        for (int i = 0; i < assets.Length; i++)
        {
            ((IUnityAssetBase)assets[i]).CopyValues(source.Assets[i],
                new PPtrConverter(source.Assets[i].Collection, collection, resolver));
        }

        IGameObject root = (IGameObject)copies[source.Root];
        ITransform transform = (ITransform)copies[source.Transform];
        transform.InitializeDefault();
        root.Name = InstanceSuffix().Replace(source.Root.Name.String, "");
        root.OverrideDirectory = "Assets/RecoveredPrefabs";
        IPrefabInstance prefab = root.CreatePrefabForRoot(collection);
        PrefabHierarchyObject.Create(collection, root, prefab);
        gameBundle.AddBundle(prefabBundle);
        return new(root, transform, assets);
    }

    private sealed class CloneResolver(Dictionary<IUnityObjectBase, IUnityObjectBase> copies, ITransform? parent) : IAssetResolver
    {
        public T? Resolve<T>(IUnityObjectBase? asset) where T : IUnityObjectBase
        {
            if (asset is null || ReferenceEquals(asset, parent))
            {
                return default;
            }
            return (T)copies.GetValueOrDefault(asset, asset);
        }
    }

    private static void AddInstance(Hierarchy match, Hierarchy source, ProcessedAssetCollection collection)
    {
        var scene = (SceneHierarchyObject)match.Root.MainAsset!;
        var prefab = (PrefabHierarchyObject)source.Root.MainAsset!;
        IPrefabInstance instance = collection.CreatePrefabInstance();
        instance.SourcePrefabP = prefab.Prefab;
        instance.Modification.TransformParent.SetAsset(collection, match.Transform.Father_C4P);

        // Keep the original objects as stripped YAML records so scene references keep their IDs.
        for (int i = 0; i < match.Assets.Length; i++)
        {
            IEditorExtension asset = match.Assets[i];
            asset.CorrespondingSourceObject_C18P = source.Assets[i];
            asset.PrefabInstance_C18P = instance;
            scene.StrippedAssets.Add(asset);
        }
        instance.MainAsset = scene;
        scene.PrefabInstances.Add(instance);

        AddOverride(source.Root, "m_Name", match.Root.Name);
        WriteVector("m_LocalPosition", match.Transform.LocalPosition_C4.CastToStruct());
        WriteVector("m_LocalScale", match.Transform.LocalScale_C4.CastToStruct());
        Quaternion rotation = match.Transform.LocalRotation_C4.CastToStruct();
        WriteVector("m_LocalRotation", new Vector3(rotation.X, rotation.Y, rotation.Z));
        AddOverride(source.Transform, "m_LocalRotation.w", Format(rotation.W));
        if (match.Transform.LocalEulerAnglesHint_C4 is { } euler)
        {
            WriteVector("m_LocalEulerAnglesHint", euler.CastToStruct());
        }
        if (match.Transform.Has_RootOrder_C4())
        {
            AddOverride(source.Transform, "m_RootOrder", match.Transform.RootOrder_C4.ToString(CultureInfo.InvariantCulture));
        }

        if (scene.SceneRoots is { } sceneRoots && match.Transform.Father_C4P is null)
        {
            for (int i = 0; i < sceneRoots.RootsP.Count; i++)
            {
                if (sceneRoots.RootsP[i] == match.Transform || sceneRoots.RootsP[i] == match.Root)
                {
                    sceneRoots.Roots[i].SetAsset(sceneRoots.Collection, instance);
                }
            }
        }

        void WriteVector(string path, Vector3 vector)
        {
            AddOverride(source.Transform, path + ".x", Format(vector.X));
            AddOverride(source.Transform, path + ".y", Format(vector.Y));
            AddOverride(source.Transform, path + ".z", Format(vector.Z));
        }

        void AddOverride(IEditorExtension target, string path, Utf8String value)
        {
            IPropertyModification modification = instance.Modification.Modifications.AddNew();
            modification.Target.SetAsset(collection, target);
            modification.PropertyPath = path;
            modification.Value = value;
        }

        static string Format(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    }
}
