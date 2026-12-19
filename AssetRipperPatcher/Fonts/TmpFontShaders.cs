using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AssetRipper.IO.Files;
using YamlDotNet.RepresentationModel;

namespace AssetRipperPatcher.Fonts;

internal static partial class TmpFontShaders
{
    private sealed record ShaderSource(string Name, string FileName, byte[] Bytes);
    private static readonly ShaderSource[] Sources = ReadSources();

    [GeneratedRegex("\\bShader\\s+\"([^\"]+)\"")]
    private static partial Regex ShaderName();

    public static bool Rebind(string fontPath, YamlMappingNode material, bool? sdf,
        IReadOnlyDictionary<string, string> index, FileSystem files, Dictionary<string, byte[]> writes)
    {
        if (!material.Children.TryGetValue("m_Shader", out YamlNode? reference) || reference is not YamlMappingNode shader)
            return false;

        string guid = TmpFontRebuilder.Value(shader, "guid");
        string? original = index.GetValueOrDefault(guid);
        string name = original is not null && files.File.Exists(original)
            ? ShaderName().Match(files.File.ReadAllText(original)).Groups[1].Value : "";
        ShaderSource? replacement = Sources.FirstOrDefault(source => source.Name.Length != 0 && source.Name == name);
        if (replacement is null && (name.Length != 0 || sdf is null))
            return false;
        replacement ??= Sources.Single(source => source.FileName == (sdf == true ? "TMP_SDF.shader" : "TMP_Bitmap.shader"));

        if (guid == GuidFor(replacement.FileName) && sdf is null) return false;

        // Resolve the exported Assets directory from the font's path, including nested folders.
        string? directory = Path.GetDirectoryName(fontPath);
        while (directory is not null && !Path.GetFileName(directory).Equals("Assets", StringComparison.OrdinalIgnoreCase))
            directory = Path.GetDirectoryName(directory);
        if (directory is null) throw new InvalidDataException("TMP font is outside the exported Assets directory.");
        string output = Path.Join(directory, "AssetRipperPatcher", "TMP Shaders");
        using (Stream license = typeof(TmpFontShaders).Assembly.GetManifestResourceStream("TmpShaderLicense")!)
        {
            using MemoryStream content = new();
            license.CopyTo(content);
            writes[Path.Join(output, "LICENSE.txt")] = content.ToArray();
        }
        foreach (ShaderSource source in Sources)
        {
            string path = Path.Join(output, source.FileName);
            string resourceGuid = GuidFor(source.FileName);
            writes[path] = source.Bytes;
            string importer = source.FileName.EndsWith(".shader", StringComparison.Ordinal) ? "ShaderImporter" : "ShaderIncludeImporter";
            writes[path + ".meta"] = Encoding.UTF8.GetBytes($"fileFormatVersion: 2\nguid: {resourceGuid}\n{importer}:\n  externalObjects: {{}}\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n");
        }
        shader.Children["fileID"] = new YamlScalarNode("4800000");
        shader.Children["guid"] = new YamlScalarNode(GuidFor(replacement.FileName));
        shader.Children["type"] = new YamlScalarNode("3");
        return true;
    }

    private static string GuidFor(string name) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes("AssetRipperPatcher/TMP Shaders/" + name)).AsSpan(0, 16));

    private static ShaderSource[] ReadSources()
    {
        var assembly = typeof(TmpFontShaders).Assembly;
        return assembly.GetManifestResourceNames().Where(name => name.StartsWith("TmpShaders.", StringComparison.Ordinal))
            .Select(name =>
            {
                using Stream stream = assembly.GetManifestResourceStream(name)!;
                using MemoryStream bytes = new();
                stream.CopyTo(bytes);
                byte[] content = bytes.ToArray();
                return new ShaderSource(ShaderName().Match(Encoding.UTF8.GetString(content)).Groups[1].Value,
                    name["TmpShaders.".Length..], content);
            }).ToArray();
    }
}
