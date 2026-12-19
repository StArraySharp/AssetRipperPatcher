using AssetRipper.Export.UnityProjects;
using AssetRipper.IO.Files;
using AssetRipper.Processing;
using AssetRipperPatcher.Patching;
using AssetRipperPatcher.Fonts;

namespace AssetRipperPatcher.Patches;

internal static class TmpFontRepairPatch
{
    [PatchMethod(typeof(ExportHandler), "GetPostExporters", PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.LowerThanNormal)]
    public static void AddFontRepairExporter(ref IEnumerable<IPostExporter> __result) =>
        __result = __result.Append(new TmpFontRepairExporter());
}

internal sealed class TmpFontRepairExporter : IPostExporter
{
    public void DoPostExport(GameData gameData, AssetRipper.Export.Configuration.FullConfiguration settings, FileSystem fileSystem)
    {
        string[] fonts = fileSystem.Directory.EnumerateFiles(settings.AssetsPath, "*.asset", SearchOption.AllDirectories)
            .Where(path =>
            {
                string text = fileSystem.File.ReadAllText(path);
                return text.Contains("m_AtlasTextures:", StringComparison.Ordinal)
                    && text.Contains("m_CharacterTable:", StringComparison.Ordinal)
                    && text.Contains("m_SourceFontFile", StringComparison.Ordinal);
            })
            .Select(path => fileSystem.Path.GetRelativePath(settings.ProjectRootPath, path).Replace('\\', '/'))
            .ToArray();
        if (fonts.Length == 0)
        {
            return;
        }
        TmpFontRebuilder.Rebuild(settings.ProjectRootPath, fonts, fileSystem);
    }
}
