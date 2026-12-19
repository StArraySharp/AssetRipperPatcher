using AssetRipper.Export.UnityProjects;
using AssetRipperPatcher.Addressables;
using AssetRipperPatcher.Patching;

namespace AssetRipperPatcher.Patches;

internal static class AddressableCatalogPatch
{
    [PatchMethod(typeof(ExportHandler), "GetPostExporters", PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.HigherThanNormal)]
    public static void AddCatalogExporter(ref IEnumerable<IPostExporter> __result)
    {
        if (!AssetTypeFilterPatch.IsTargeted)
            __result = __result.Append(new AddressableCatalogExporter());
    }
}
