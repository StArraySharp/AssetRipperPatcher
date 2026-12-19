using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Scripts;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipperPatcher.Patching;

namespace AssetRipperPatcher.Patches;

internal static class AdofaiScriptFolderPatch
{
    [PatchMethod(typeof(ScriptExportCollection), nameof(ScriptExportCollection.Export), OverrideIndex = 1, PatchType = PatchType.Postfix)]
    public static void AfterScriptExport(IExportContainer container, string projectDirectory, FileSystem fileSystem, ref bool __result)
    {
        RenameEditorFolder(projectDirectory, __result);
        if (__result) VideoBloomPatch.RepairExport(projectDirectory, fileSystem);
    }

    internal static void RenameEditorFolder(string projectDirectory, bool exported)
    {
        if (!exported)
        {
            return;
        }

        // Both paths are fixed descendants of the exported project's script directory.
        string parent = Path.Combine(Path.GetFullPath(projectDirectory), "Assets", "Scripts", "Assembly-CSharp", "ADOFAI");
        string source = Path.Combine(parent, "Editor");
        if (!Directory.Exists(source))
        {
            return;
        }

        string destination = Path.Combine(parent, "RuntimeEditor");
        for (int suffix = 1; Directory.Exists(destination) || File.Exists(destination)
            || File.Exists(destination + ".meta"); suffix++)
        {
            destination = Path.Combine(parent, $"RuntimeEditor_{suffix}");
        }

        Directory.Move(source, destination);
        try
        {
            if (File.Exists(source + ".meta"))
            {
                File.Move(source + ".meta", destination + ".meta");
            }
        }
        catch
        {
            Directory.Move(destination, source);
            throw;
        }

        Logger.Info(LogCategory.Export, $"[Scripts] Renamed '{source}' to '{destination}'.");
    }
}
