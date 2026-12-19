using AssetRipper.Assets;
using AssetRipper.Assets.Bundles;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.PathIdMapping;
using AssetRipper.Export.UnityProjects.Project;
using AssetRipper.Export.UnityProjects.Scripts;
using AssetRipperPatcher.Patching;
using HarmonyLib;

namespace AssetRipperPatcher.Patches;

internal static class AssetTypeFilterPatch
{
    internal static HashSet<IUnityObjectBase>? Selection;
    internal static bool IncludeDependencies;
    internal static string? Name, PathPattern, Collection;
    internal static long? PathId;
    internal static bool HasSelector => Name != null || PathPattern != null || Collection != null || PathId.HasValue;
    internal static bool IsTargeted => HasSelector || Selection != null;

    [PatchMethod(typeof(ExportHandler), "GetPostExporters", PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.High)]
    public static void SkipWholeGameCopies(ref IEnumerable<IPostExporter> __result)
    {
        if (IsTargeted)
            __result = __result.Where(p => p is not (StreamingAssetsPostExporter or DllPostExporter or PathIdMapExporter));
    }

    internal static bool Matches(IUnityObjectBase asset)
    {
        static bool Match(string? pattern, string? value) => pattern == null ||
            System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, value ?? "", ignoreCase: true);
        return (AppState.CommandLineFilter?.IsMatch(asset.ClassName) ?? true)
            && (PathId == null || asset.PathID == PathId)
            && Match(Collection, asset.Collection.Name)
            && Match(Name, asset.GetBestName())
            && Match(PathPattern?.Replace('\\', '/'), (asset.OriginalPath ?? asset.OverridePath)?.Replace('\\', '/'));
    }

    [PatchMethod(typeof(ProjectExporter), "CreateCollections", PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.HigherThanNormal)]
    public static void FilterCollections(GameBundle fileCollection, ref List<IExportCollection> __result)
    {
        if (Selection is null && AppState.CommandLineFilter is null && !HasSelector) return;
        var selected = Selection;
        var matched = __result.Where(c => c.Assets.Any(a => selected?.Contains(a) ?? Matches(a))).ToList();
        if (matched.Count == 0 && (HasSelector || selected != null))
            throw new InvalidOperationException("No export collection matches the requested assets.");
        var kept = (selected is null ? !AppState.StrictOnly : IncludeDependencies)
            ? ExpandWithDependencies(matched, __result) : matched;
        Console.WriteLine($"[AssetFilter] Matched {matched.Count}, kept {kept.Count}/{__result.Count} collections.");
        __result = kept;
    }

    internal static List<IExportCollection> ExpandWithDependencies(List<IExportCollection> seeds, List<IExportCollection> all)
    {
        Dictionary<IUnityObjectBase, IExportCollection> owner = new(ReferenceEqualityComparer.Instance);
        foreach (var collection in all)
            foreach (var asset in collection.Assets) owner.TryAdd(asset, collection);

        // A collection is exported as a unit. Follow every member's dependencies,
        // even if the collection was reached through just one of its sub-assets.
        HashSet<IExportCollection> kept = new(seeds, ReferenceEqualityComparer.Instance);
        Queue<IExportCollection> pending = new(seeds);
        while (pending.TryDequeue(out var collection))
            foreach (var asset in collection.Assets)
                foreach (var reference in PPtrCollector.DirectReferences(asset))
                    if (owner.TryGetValue(reference, out var next) && kept.Add(next)) pending.Enqueue(next);

        return all.Where(kept.Contains).ToList();
    }
}
