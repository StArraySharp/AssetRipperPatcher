using AssetRipper.Assets;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.IO.Files;
using AssetRipper.Primitives;
using AssetRipper.Processing;
using AssetRipper.Processing.Prefabs;
using AssetRipperPatcher.Patching;

namespace AssetRipperPatcher.Patches;

internal static class PrefabOutliningPatch
{
    [AccessProperty(typeof(ExportHandler), "Settings")]
    private static readonly InstanceProperty<ExportHandler, FullConfiguration> Settings = new();

    [PatchMethod(typeof(ExportHandler), nameof(ExportHandler.Process), PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.Normal)]
    public static void OutlinePrefabs(ExportHandler __instance, GameData gameData)
    {
        if (Settings.Get(__instance).ProcessingSettings.EnablePrefabOutlining)
        {
            PrefabOutliner.Process(gameData);
        }
    }

    [PatchMethod(typeof(ProjectAssetContainer), nameof(ProjectAssetContainer.CreateExportPointer), PatchType = PatchType.Postfix)]
    public static void UsePrefabImporterReference(IUnityObjectBase asset, ref MetaPtr __result)
    {
        // Modern prefabs are imported assets, including pointers to their individual objects.
        if (asset.MainAsset is PrefabHierarchyObject prefab && prefab.Prefab.Has_SourcePrefab_PPtr_PrefabInstance()
            && !__result.GUID.IsZero && __result.GUID != UnityGuid.MissingReference)
        {
            __result = __result with { AssetType = AssetType.Meta };
        }
    }
}
