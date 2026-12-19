namespace AssetRipperPatcher.Addressables;

internal sealed record CatalogKey(string Type, string Value);

internal sealed record CatalogLocation(
    uint Id, string? Address, string InternalId, string Provider, string? ResourceType, uint[] Dependencies)
{
    public List<CatalogKey> Keys { get; } = [];

    public bool IsBundle => Provider.EndsWith(".AssetBundleProvider", StringComparison.Ordinal)
        || ResourceType == "UnityEngine.ResourceManagement.ResourceProviders.IAssetBundleResource";

    public string[] GetBundlePaths(IReadOnlyDictionary<uint, CatalogLocation> locations)
    {
        HashSet<uint> visited = [Id];
        HashSet<string> bundles = new(StringComparer.Ordinal);
        Stack<uint> pending = new(Dependencies);
        while (pending.TryPop(out uint id))
        {
            if (!visited.Add(id))
            {
                continue;
            }
            CatalogLocation dependency = locations[id];
            if (dependency.IsBundle)
            {
                bundles.Add(dependency.InternalId);
            }
            foreach (uint next in dependency.Dependencies)
            {
                pending.Push(next);
            }
        }
        return bundles.Order(StringComparer.Ordinal).ToArray();
    }
}

internal sealed record AddressableCatalog(string Format, string? LocatorId, CatalogLocation[] Locations);
