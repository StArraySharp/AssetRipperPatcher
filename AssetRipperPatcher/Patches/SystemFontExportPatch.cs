using AssetRipper.Assets;
using AssetRipper.Export.UnityProjects.Miscellaneous;
using AssetRipper.Import.Logging;
using AssetRipper.SourceGenerated.Classes.ClassID_128;
using AssetRipperPatcher.Fonts;
using AssetRipperPatcher.Patching;

namespace AssetRipperPatcher.Patches;

internal static class SystemFontExportPatch
{
    [PatchMethod(typeof(FontAssetExporter), nameof(FontAssetExporter.TryCreateCollection), OverrideIndex = 1, PatchType = PatchType.Prefix)]
    public static void RestoreSystemFont(IUnityObjectBase asset)
    {
        if (asset.MainAsset is not IFont font || font.FontData.Length != 0) return;
        string? path = SystemFontResolver.Resolve(new[] { font.Name.String }.Concat(font.FontNames.Select(name => name.String)), font.DefaultStyle);
        if (path is null)
        {
            Logger.Warning(LogCategory.Export, $"[Font] Source font for '{font.Name}' could not be found in the Windows font directories.");
            return;
        }
        try
        {
            // Populate the export model before collection creation so the regular
            // font exporter, reference mapping, and deduplication all see the data.
            font.FontData = File.ReadAllBytes(path);
            Logger.Info(LogCategory.Export, $"[Font] '{font.Name}' will be exported from '{path}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warning(LogCategory.Export, $"[Font] Could not read '{path}': {ex.Message}");
        }
    }
}
