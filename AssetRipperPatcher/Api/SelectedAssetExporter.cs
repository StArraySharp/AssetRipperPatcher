using System.Text;
using AssetRipper.GUI.Web;
using AssetRipperPatcher.Patches;
using AssetRipper.Assets;
using AssetRipper.Export.Configuration;
using AssetRipper.Import.AssetCreation;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.SourceGenerated.Classes.ClassID_48;
using AssetRipper.SourceGenerated.Classes.ClassID_49;
using AssetRipper.SourceGenerated.Classes.ClassID_83;
using AssetRipper.SourceGenerated.Classes.ClassID_115;
using AssetRipper.SourceGenerated.Classes.ClassID_128;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipperPatcher.Shader.AssetRipper.Export.Modules.Shaders.Exporters;

namespace AssetRipperPatcher.Api;

internal static class SelectedAssetExporter
{
    // Both the list and the export endpoint use this list. The first format is the default.
    internal static string[] Formats(IUnityObjectBase asset)
    {
        List<string> formats = [];
        if (AssetProbe.HasImage(asset)) formats.AddRange(["png", "jpeg", "tga", "bmp", "exr", "hdr"]);
        if (AssetProbe.HasAudio(asset)) formats.AddRange(["audio", "wav", "raw"]);
        if (AssetProbe.HasModel(asset)) formats.Add("glb");
        if (AssetProbe.HasFont(asset)) formats.Add("font");
        if (AssetProbe.HasVideo(asset)) formats.Add("video");
        switch (asset)
        {
            case IShader: formats.Add("shader"); break;
            case IMonoScript: formats.Add("stub"); break;
            case ITextAsset: formats.AddRange(["bytes", "txt"]); break;
            case RawDataObject { RawData.Length: > 0 }: formats.Add("raw"); break;
        }
        formats.Add("json");
        formats.Add("yaml");
        return formats.ToArray();
    }

    internal static string Export(SelectedExportRequest request, Action<int, int> progress)
    {
        IUnityObjectBase[] roots = request.Assets.Distinct().Select(id =>
            AssetProbe.FindAsset(id.CollectionPath, id.PathId)
                ?? throw new InvalidDataException(LocalizedText.Get("selection.missing"))).ToArray();
        if (request.Format == "project")
        {
            AssetTypeFilterPatch.Selection = new(roots, ReferenceEqualityComparer.Instance);
            AssetTypeFilterPatch.IncludeDependencies = request.IncludeDependencies;
            try
            {
                ProjectOutput.Run(request.OutputPath, true, true, ProjectOutput.ExportLoaded);
                return request.OutputPath;
            }
            finally
            {
                AssetTypeFilterPatch.Selection = null;
                AssetTypeFilterPatch.IncludeDependencies = false;
            }
        }
        var items = request.IncludeDependencies ? DependencyIndex.Expand(roots).ToArray() : roots;
        int failed = 0;
        string? firstError = null;
        Directory.CreateDirectory(request.OutputPath);
        for (int i = 0; i < items.Length; i++)
        {
            var asset = items[i];
            try
            {
                Write(asset, i < roots.Length ? request.Format : "auto", request.OutputPath);
            }
            catch (Exception ex)
            {
                failed++;
                string detail = $"{asset.Collection.Name} / {asset.PathID} — {ex.Message}";
                firstError ??= detail;
                Logger.Warning(LogCategory.Export, detail);
            }
            progress(i + 1, items.Length);
        }
        if (failed > 0)
            throw new InvalidOperationException($"{LocalizedText.Get("export.failed")} ({failed}/{items.Length}) — {firstError}");
        return request.OutputPath;
    }

    internal static string Write(IUnityObjectBase asset, string format, string directory)
    {
        string[] formats = Formats(asset);
        if (format == "auto") format = formats[0];
        if (!formats.Contains(format)) throw new InvalidDataException($"{asset.ClassName} / {format}");

        var (data, extension) = ConvertAsset(asset, format);
        if (extension.Length is < 1 or > 12 || !extension.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException(extension);
        if (data is null || (data.Length == 0 && asset is not ITextAsset))
            throw new InvalidDataException($"{asset.GetBestName()} — {format}");
        string name = FileSystem.FixInvalidFileNameCharacters(asset.GetBestName()).Trim(' ', '.');
        if (name.Length == 0) name = $"{asset.ClassName}_{asset.PathID}";
        if (!name.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) name += "." + extension;
        string path = Path.Join(directory, LocalFileSystem.Instance.GetUniqueName(directory, name, 240));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        stream.Write(data);
        return path;
    }

    private static (byte[]? Data, string Extension) ConvertAsset(IUnityObjectBase asset, string format)
    {
        if (ImageExportFormat.TryGetFromExtension(format, out var image))
            return (AssetProbe.GetImageBytes(asset, image), format);

        switch (format)
        {
            case "audio":
            case "wav":
                var audio = AssetProbe.GetAudioBytes(asset, format);
                if (audio is null || (format == "wav" && audio.Value.Mime != "audio/wav"))
                    throw new InvalidDataException($"{asset.GetBestName()} — {format}");
                return (audio.Value.Data, audio.Value.Mime["audio/".Length..]);
            case "raw":
                return (asset is IAudioClip clip ? clip.GetAudioData() : AssetProbe.GetRawBytes(asset)?.Data, "bin");
            case "glb": return (AssetProbe.GetModelBytes(asset), "glb");
            case "font":
                return AssetProbe.TryGetFontData((IFont)asset, out var font, out var ext, out _)
                    ? (font, ext!) : (null, "dat");
            case "video":
                var video = AssetProbe.GetVideoBytes(asset);
                string? suffix = video?.Mime["video/".Length..].ToLowerInvariant();
                return (video?.Data, suffix is "mp4" or "webm" or "mov" or "ogv" or "avi" or "asf" or "wmv" or "m4v" or "mpg" or "mpeg" ? suffix : "bin");
            case "shader":
                var shader = (IShader)asset;
                string? code = ShaderRipperExporter.TryDecompile(shader);
                if (string.IsNullOrWhiteSpace(code) && shader.Has_Script()) code = shader.Script;
                return (string.IsNullOrWhiteSpace(code) ? null : Encoding.UTF8.GetBytes(code), "shader");
            case "stub": return (Encoding.UTF8.GetBytes(AssetRipper.Export.UnityProjects.Scripts.EmptyScript.GetContent((IMonoScript)asset)), "cs");
            case "bytes":
            case "txt": return (((ITextAsset)asset).Script_C49.Data.ToArray(), format);
            case "json": return (Encoding.UTF8.GetBytes(AssetProbe.GetJson(asset, strict: true)!), "json");
            case "yaml": return (Encoding.UTF8.GetBytes(AssetProbe.GetYaml(asset, strict: true)!), "yaml");
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }
}
