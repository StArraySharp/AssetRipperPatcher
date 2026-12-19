using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;

namespace AssetRipperPatcher.Patches;

internal static class VideoBloomPatch
{
    internal static void RepairExport(string projectDirectory, FileSystem fileSystem)
    {
        string path = fileSystem.Path.Join(fileSystem.Path.Join(projectDirectory, "Assets", "Scripts"), "Assembly-CSharp", "VideoBloom.cs");
        if (!fileSystem.File.Exists(path)) return;
        string source = fileSystem.File.ReadAllText(path);
        string repaired = Repair(source);
        if (repaired == source) return;
        fileSystem.File.WriteAllText(path, repaired);
        Logger.Info(LogCategory.Export, "[Scripts] Fixed premature temporary texture releases in VideoBloom.BloomBlit.");
    }

    internal static string Repair(string source)
    {
        // The loop transfers ownership of its last temporary to renderTexture.
        // Releasing the alias here lets the pool hand the same texture to the next Blit.
        if (!source.Contains("class VideoBloom : PostEffectsBase", StringComparison.Ordinal)) return source;
        int start = source.IndexOf("private void BloomBlit(", StringComparison.Ordinal);
        if (start < 0) return source;
        int end = source.IndexOf("private void OnRenderImage(", start, StringComparison.Ordinal);
        if (end < 0) return source;
        string body = source[start..end];
        var lines = body.Split('\n').ToList();
        int cursor = 0;
        foreach (var (alias, output) in new[] { ("renderTexture2", "blur1"), ("renderTexture3", "blur2") })
        {
            if (!Find($"Graphics.Blit(renderTexture, {alias}, videoBloomMaterial, 0);")
                || !Find("RenderTexture.ReleaseTemporary(renderTexture);")
                || !Find($"renderTexture = {alias};")) return source;
            if (cursor < lines.Count && lines[cursor].Trim() == "num4 *= 1.4142135f;") cursor++;
            if (cursor + 1 >= lines.Count || lines[cursor].Trim() != "}"
                || lines[cursor + 1].Trim() != $"RenderTexture.ReleaseTemporary({alias});") return source;
            lines.RemoveAt(cursor + 1);
            if (!Find($"Graphics.Blit(renderTexture, {output}, videoBloomMaterial, 1);")) return source;
        }
        if (!Find("RenderTexture.ReleaseTemporary(renderTexture);")) return source;
        return source[..start] + string.Join('\n', lines) + source[end..];

        bool Find(string statement)
        {
            while (cursor < lines.Count)
                if (lines[cursor++].Trim() == statement) return true;
            return false;
        }
    }
}
