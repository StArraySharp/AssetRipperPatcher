using System.Runtime.CompilerServices;
using AssetRipper.Assets.Bundles;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipperPatcher.Patching;

namespace AssetRipperPatcher.Patches;

internal static class AssetDeduplicationPatch
{
    private static readonly ConditionalWeakTable<ProjectExporter, FullConfiguration> Settings = new();

    [PatchMethod(typeof(ProjectExporter), ".ctor", PatchType = PatchType.Postfix)]
    public static void TrackSettings(ProjectExporter __instance, FullConfiguration settings, IAssemblyManager assemblyManager) =>
        Settings.Add(__instance, settings);

    // Run after --only and its dependency closure so every canonical asset will be exported.
    [PatchMethod(typeof(ProjectExporter), "CreateCollections", PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.LowerThanNormal)]
    public static void Deduplicate(ProjectExporter __instance, GameBundle fileCollection, ref List<IExportCollection> __result)
    {
        if (Settings.TryGetValue(__instance, out FullConfiguration? settings)
            && settings.ProcessingSettings.EnableAssetDeduplication)
        {
            AssetDeduplicator.Merge(__result);
        }
    }
}
