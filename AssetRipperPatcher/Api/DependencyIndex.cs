using AssetRipper.Assets;
using AssetRipper.Assets.Bundles;
using AssetRipper.Import.Logging;
using System.Runtime.CompilerServices;

namespace AssetRipperPatcher.Api;

internal static class DependencyIndex
{
    // Build the reverse graph only when the user requests it. Weak keys allow reset
    // to release the entire game, including cyclic asset references.
    private static readonly ConditionalWeakTable<GameBundle, Lazy<Dictionary<IUnityObjectBase, List<IUnityObjectBase>>>> Cache = new();

    internal static IEnumerable<IUnityObjectBase> Direct(IUnityObjectBase asset)
    {
        HashSet<IUnityObjectBase> seen = new(ReferenceEqualityComparer.Instance);
        foreach (var (_, pointer) in asset.FetchDependencies())
            if (!pointer.IsNull && asset.Collection.TryGetAsset(pointer.FileID, pointer.PathID) is { } target && seen.Add(target))
                yield return target;
    }

    private static Dictionary<IUnityObjectBase, List<IUnityObjectBase>> Build(GameBundle bundle)
    {
        Dictionary<IUnityObjectBase, List<IUnityObjectBase>> reverse = new(ReferenceEqualityComparer.Instance);
        int skipped = 0;
        foreach (var source in bundle.FetchAssets())
        {
            try
            {
                foreach (var target in Direct(source))
                {
                    if (!reverse.TryGetValue(target, out var list)) reverse[target] = list = [];
                    list.Add(source);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (++skipped <= 3) Logger.Warning(LogCategory.Export, $"[Dependencies] {source.PathID}: {ex.Message}");
            }
        }
        if (skipped > 0) Logger.Warning(LogCategory.Export, $"[Dependencies] Skipped {skipped} malformed objects.");
        return reverse;
    }

    internal static IReadOnlyList<IUnityObjectBase> References(GameBundle bundle, IUnityObjectBase asset, bool incoming)
    {
        if (!incoming) return Direct(asset).ToArray();
        var reverse = Cache.GetValue(bundle, static game => new(() => Build(game))).Value;
        return reverse.TryGetValue(asset, out var list) ? list : [];
    }

    internal static IEnumerable<IUnityObjectBase> Expand(IEnumerable<IUnityObjectBase> roots)
    {
        HashSet<IUnityObjectBase> visited = new(ReferenceEqualityComparer.Instance);
        var pending = new Queue<IUnityObjectBase>(roots.Where(visited.Add));
        while (pending.TryDequeue(out var asset))
        {
            yield return asset;
            foreach (var other in Direct(asset))
                if (visited.Add(other)) pending.Enqueue(other);
        }
    }
}
