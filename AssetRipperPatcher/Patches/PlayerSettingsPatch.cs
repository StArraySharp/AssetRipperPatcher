using System.Buffers.Binary;
using System.Text.RegularExpressions;
using AsmResolver.PE;
using AsmResolver.PE.Win32Resources;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.Processing;
using AssetRipperPatcher.Patching;
using AssetRipperPatcher.Preprocessing;
using StbImageNext;
using StbImageNext.Encoders;

namespace AssetRipperPatcher.Patches;

internal sealed class PlayerSettingsPatch : IPostExporter
{
    [PatchMethod(typeof(ExportHandler), "GetPostExporters", PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.Normal)]
    public static void AddPlayerSettingsExporter(ref IEnumerable<IPostExporter> __result) =>
        __result = __result.Append(new PlayerSettingsPatch());

    public void DoPostExport(GameData gameData, FullConfiguration settings, FileSystem fileSystem)
    {
        if (gameData.PlatformStructure is not { GameDataPath: { } dataPath } platform) return;
        string path = fileSystem.Path.Join(settings.ProjectRootPath, "ProjectSettings", "ProjectSettings.asset");
        if (!fileSystem.File.Exists(path)) return;
        string original = fileSystem.File.ReadAllText(path);
        var (company, product) = PreprocessorGameContextResolver.ReadAppInfo(dataPath, fileSystem);
        string yaml = FillNames(original, company, product);
        if (platform.RootPath is { } root && platform.Name is { } name && fileSystem is LocalFileSystem
            && yaml.Contains("  m_BuildTargetIcons: []", StringComparison.Ordinal))
        {
            string exe = Path.Join(root, name + ".exe");
            if (File.Exists(exe))
            {
                try
                {
                    if (ReadIcon(exe) is { } png)
                        yaml = InstallIcon(yaml, settings.AssetsPath, png);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Logger.Warning(LogCategory.Export, $"[PlayerSettings] Skipped application icon: {ex.Message}");
                }
            }
        }
        if (yaml != original) fileSystem.File.WriteAllText(path, yaml);
    }

    internal static string FillNames(string yaml, string? company, string? product) =>
        Regex.Replace(yaml, @"(?m)^  (companyName|productName):[ \t]*(?=\r?$)", match =>
        {
            string key = match.Groups[1].Value;
            string? value = key == "companyName" ? company : product;
            return string.IsNullOrWhiteSpace(value) ? match.Value : $"  {key}: {Newtonsoft.Json.JsonConvert.ToString(value)}";
        });

    internal static string InstallIcon(string yaml, string assets, byte[] png)
    {
        string path = Path.Join(assets, "AssetRipperPatcher", "ApplicationIcon.png");
        if (File.Exists(path) || File.Exists(path + ".meta")) return yaml;
        string guid = AppState.DeterministicGuid
            ? DeterministicGuidPatch.Derive(AppState.GuidSeed, "player-icon", "ApplicationIcon.png").ToString()
            : Guid.NewGuid().ToString("N");
        string icons = $$"""
            m_BuildTargetIcons:
              - m_BuildTarget:
                m_Icons:
                - serializedVersion: 2
                  m_Icon: {fileID: 2800000, guid: {{guid}}, type: 3}
                  m_Width: 128
                  m_Height: 128
                  m_Kind: 0
            """;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, png);
        File.WriteAllText(path + ".meta", $"fileFormatVersion: 2\nguid: {guid}\nTextureImporter:\n  serializedVersion: 13\n  mipmaps:\n    enableMipMap: 0\n  textureType: 0\n  textureShape: 1\n  alphaIsTransparency: 1\n");
        Logger.Info(LogCategory.Export, $"[PlayerSettings] Restored application icon to {path}");
        return yaml.Replace("m_BuildTargetIcons: []", icons, StringComparison.Ordinal);
    }

    // Read resources as data. Never load the game executable into the process.
    internal static byte[]? ReadIcon(string path)
    {
        var resources = PEImage.FromFile(path).Resources;
        if (resources is null || !resources.TryGetDirectory((uint)ResourceType.GroupIcon, out var groups)
            || !resources.TryGetDirectory((uint)ResourceType.Icon, out var images)) return null;
        var group = groups.Entries.OfType<ResourceDirectory>().FirstOrDefault();
        if (group is null || ReadResource(group) is not { Length: >= 6 } bytes
            || BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2)) != 1) return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4));
        if (count > (bytes.Length - 6) / 14) return null;
        var choices = new List<(int Size, int Bits, ushort Id)>();
        for (int i = 0; i < count; i++)
        {
            var entry = bytes.AsSpan(6 + i * 14, 14);
            if (entry[0] == entry[1])
                choices.Add((entry[0] == 0 ? 256 : entry[0], BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(entry[12..])));
        }
        foreach (var choice in choices.OrderByDescending(c => c.Size).ThenByDescending(c => c.Bits))
            if (images.TryGetDirectory(choice.Id, out var image) && ReadResource(image) is { } data
                && DecodeIcon(data, choice.Size) is { } png) return png;
        return null;

        static byte[]? ReadResource(ResourceDirectory directory)
        {
            var data = directory.Entries.OfType<ResourceData>().FirstOrDefault();
            return data is { CanRead: true } && data.Contents?.GetPhysicalSize() <= 1024 * 1024
                ? data.CreateReader().ReadToEnd() : null;
        }
    }

    internal static byte[]? DecodeIcon(byte[] data, int size)
    {
        if (size is < 1 or > 256 || data.Length < 40) return null;
        if (data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)) == size &&
                BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)) == size ? data : null;

        // Uncompressed 32-bit Windows icons store bottom-up BGRA followed by a 1-bit AND mask.
        int Int32(int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
        if (Int32(0) != 40 || Int32(4) != size || Int32(8) != size * 2 || Int32(16) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14)) != 32 || data.Length < 40 + size * size * 4)
            return null;
        var rgba = new byte[size * size * 4];
        bool hasAlpha = false;
        for (int i = 0; i < size * size; i++)
        {
            int src = 40 + ((size - 1 - i / size) * size + i % size) * 4;
            rgba[i * 4] = data[src + 2];
            rgba[i * 4 + 1] = data[src + 1];
            rgba[i * 4 + 2] = data[src];
            rgba[i * 4 + 3] = data[src + 3];
            hasAlpha |= data[src + 3] != 0;
        }
        if (!hasAlpha)
        {
            int stride = (size + 31) / 32 * 4;
            int mask = 40 + rgba.Length;
            if (data.Length < mask + stride * size) return null;
            for (int i = 0; i < size * size; i++)
            {
                int row = size - 1 - i / size;
                int x = i % size;
                if ((data[mask + row * stride + x / 8] & (128 >> (x % 8))) == 0)
                    rgba[i * 4 + 3] = 255;
            }
        }
        using MemoryStream output = new();
        PngEncoder.EncodeToStream(output, rgba, size, size, ColorComponents.RedGreenBlueAlpha);
        return output.ToArray();
    }
}
