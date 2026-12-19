using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.Primitives;
using YamlDotNet.RepresentationModel;

namespace AssetRipperPatcher.Fonts;

/// <summary>Rebuilds exported TMP data using source fonts, without loading Unity assemblies.</summary>
internal static partial class TmpFontRebuilder
{
    [GeneratedRegex(@"(?m)^guid: ([a-fA-F0-9]{32})\s*$")]
    private static partial Regex MetaGuid();
    [GeneratedRegex(@"(?m)^  m_text: (.*)$")]
    private static partial Regex TextField();

    internal static void Rebuild(string project, IEnumerable<string> fontPaths, FileSystem files)
    {
        string assets = files.Path.Join(project, "Assets");
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string meta in files.Directory.EnumerateFiles(assets, "*.meta", SearchOption.AllDirectories))
        {
            Match guid = MetaGuid().Match(files.File.ReadAllText(meta));
            if (guid.Success)
                index.TryAdd(guid.Groups[1].Value, meta[..^5]);
        }
        var materials = files.Directory.EnumerateFiles(assets, "*.mat", SearchOption.AllDirectories).ToArray();
        HashSet<uint> sceneCharacters = [];
        foreach (string extension in new[] { "*.unity", "*.prefab" })
        {
            foreach (string path in files.Directory.EnumerateFiles(assets, extension, SearchOption.AllDirectories))
            {
                foreach (Match match in TextField().Matches(files.File.ReadAllText(path)))
                {
                    // Parse quoted scalar escapes such as \u4E00 before collecting code points.
                    try
                    {
                        var scalar = new YamlStream();
                        scalar.Load(new StringReader("text: " + match.Groups[1].Value));
                        AddCharacters(sceneCharacters, Value((YamlMappingNode)scalar.Documents[0].RootNode, "text"));
                    }
                    catch (YamlDotNet.Core.YamlException)
                    {
                        AddCharacters(sceneCharacters, match.Groups[1].Value);
                    }
                }
            }
        }

        int repaired = 0;
        int skipped = 0;
        foreach (string relative in fontPaths)
        {
            string path = files.Path.Join(project, relative);
            try
            {
                if (RebuildFont(path, files, index, materials, sceneCharacters)) repaired++;
                else skipped++;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException
                or ArgumentException or YamlDotNet.Core.YamlException or DllNotFoundException or EntryPointNotFoundException)
            {
                skipped++;
                Logger.Warning(LogCategory.Export, $"[TMP] '{relative}' was retained: {exception.Message}");
            }
        }
        Logger.Info(LogCategory.Export, $"[TMP] Rebuilt {repaired} font asset(s), retained {skipped} font asset(s).");
    }

    internal static bool RebuildFont(string path, FileSystem files, IReadOnlyDictionary<string, string> index,
        IEnumerable<string> materials, IReadOnlySet<uint> sceneCharacters)
    {
        UnityYaml document = UnityYaml.Read(files.File.ReadAllText(path));
        YamlMappingNode font = document.Body;
        if (!font.Children.ContainsKey("m_CharacterTable") || !font.Children.ContainsKey("m_AtlasTextures"))
            throw new InvalidDataException("The asset has no supported TMP character and atlas tables.");
        YamlMappingNode face = Map(font, "m_FaceInfo");
        string sourceGuid = ReferenceGuid(font, "m_SourceFontFile") ?? "";
        if (sourceGuid.Length == 0) sourceGuid = Value(font, "m_SourceFontFileGUID");
        string? source = index.GetValueOrDefault(sourceGuid);
        if (source is null || !IsFont(source))
        {
            string family = Value(face, "m_FamilyName");
            string name = Value(font, "m_Name").Split(" SDF", StringSplitOptions.None)[0];
            string[] matches = index.Values.Where(IsFont).Where(candidate =>
                Normalize(Path.GetFileNameWithoutExtension(candidate)) == Normalize(name)
                || Normalize(Path.GetFileNameWithoutExtension(candidate)) == Normalize(family)).Distinct().ToArray();
            if (matches.Length != 1)
            {
                // A static font can supply the material for all its fallback submeshes, even
                // when it has no source font and almost no glyphs of its own.
                var shaderWrites = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                int rebound = 0;
                foreach (var (materialPath, material, _, _) in FontMaterials(font, files, index, materials))
                {
                    if (!TmpFontShaders.Rebind(path, material.Body, null, index, files, shaderWrites))
                        continue;
                    shaderWrites[materialPath] = Encoding.UTF8.GetBytes(material.Save());
                    rebound++;
                }
                Commit(files, shaderWrites);
                Logger.Warning(LogCategory.Export, $"[TMP] '{path}': no unique source font. Retained atlas and glyphs, rebound {rebound} material(s).");
                return false;
            }
            source = matches[0];
            sourceGuid = index.First(pair => pair.Value == source).Key;
        }

        int pointSize = Math.Clamp(Number(face, "m_PointSize", 36), 1, 512);
        int padding = Math.Clamp(Number(font, "m_AtlasPadding", 5), 1, 31);
        int spread = padding + 1;
        bool sdf = (Number(font, "m_AtlasRenderMode", 4165) & 4096) != 0;
        int width = Math.Clamp(Number(font, "m_AtlasWidth", 1024), 64, 4096);
        int height = Math.Clamp(Number(font, "m_AtlasHeight", 1024), 64, 4096);
        HashSet<uint> characters = [];
        Dictionary<uint, YamlNode> characterScales = [];
        Dictionary<uint, YamlNode> glyphScales = [];
        if (font.Children.TryGetValue("m_GlyphTable", out YamlNode? oldGlyphs) && oldGlyphs is YamlSequenceNode oldTable)
        {
            foreach (YamlMappingNode glyph in oldTable)
                if (glyph.Children.TryGetValue("m_Scale", out YamlNode? scale))
                    glyphScales[(uint)Number(glyph, "m_Index", 0)] = scale;
        }
        var originalCharacters = font["m_CharacterTable"] as YamlSequenceNode;
        if (originalCharacters is not null)
        {
            foreach (YamlMappingNode character in originalCharacters)
            {
                uint unicode = checked((uint)Number(character, "m_Unicode", 0));
                characters.Add(unicode);
                if (character.Children.TryGetValue("m_Scale", out YamlNode? scale)) characterScales[unicode] = scale;
            }
        }
        bool dynamic = Number(font, "m_AtlasPopulationMode", 0) != 0;
        if (characters.Count == 0 || dynamic)
        {
            characters.UnionWith(Enumerable.Range(32, 95).Select(value => (uint)value));
            characters.UnionWith(sceneCharacters);
            // TMP looks up its ellipsis when laying out the first text object.
            if (dynamic) characters.Add(0x2026);
        }

        using var rasterizer = new FreeTypeFontRasterizer(files.File.ReadAllBytes(source),
            Number(face, "m_FaceIndex", 0), pointSize, spread, sdf);
        var atlas = new TmpFontAtlas(width, height);
        Dictionary<uint, PackedGlyph> glyphs = [];
        YamlSequenceNode characterTable = new();
        List<uint> missing = [];
        foreach (uint unicode in characters.Order())
        {
            uint id = rasterizer.GetGlyphIndex(unicode);
            if (id == 0)
            {
                missing.Add(unicode);
                continue;
            }
            if (!glyphs.ContainsKey(id))
                glyphs.Add(id, atlas.Add(rasterizer.Render(id)));
            characterTable.Add(new YamlMappingNode
            {
                { "m_ElementType", Scalar(1) }, { "m_Unicode", Scalar(unicode) },
                { "m_GlyphIndex", Scalar(id) }, { "m_Scale", characterScales.GetValueOrDefault(unicode) ?? Scalar(1) },
            });
        }
        if (glyphs.Count == 0 || !dynamic && missing.Count > 0)
            throw new InvalidDataException($"The source font cannot reproduce {missing.Count} required character(s).");

        YamlSequenceNode glyphTable = new();
        foreach (PackedGlyph packed in glyphs.Values)
        {
            RasterGlyph glyph = packed.Glyph;
            int border = sdf && glyph.Width != 0 ? spread : 0;
            glyphTable.Add(new YamlMappingNode
            {
                { "m_Index", Scalar(glyph.Index) },
                { "m_Metrics", new YamlMappingNode
                    {
                        { "m_Width", Scalar(glyph.MetricWidth) }, { "m_Height", Scalar(glyph.MetricHeight) },
                        { "m_HorizontalBearingX", Scalar(glyph.BearingX) }, { "m_HorizontalBearingY", Scalar(glyph.BearingY) },
                        { "m_HorizontalAdvance", Scalar(glyph.Advance) },
                    }
                },
                { "m_GlyphRect", Rect(packed.X + border, packed.Y + border,
                    glyph.Width - border * 2, glyph.Height - border * 2) },
                { "m_Scale", glyphScales.GetValueOrDefault(glyph.Index) ?? Scalar(1) },
                { "m_AtlasIndex", Scalar(packed.Atlas) }, { "m_ClassDefinitionType", Scalar(0) },
            });
        }

        // Use a private atlas per rebuilt font. Shared exported textures can still serve other assets.
        var writes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        string[] atlasGuids = new string[atlas.Pages.Count];
        YamlSequenceNode atlasReferences = new();
        for (int i = 0; i < atlas.Pages.Count; i++)
        {
            string atlasPath = Path.ChangeExtension(path, null) + $".rebuilt-atlas-{i}.png";
            string metaPath = atlasPath + ".meta";
            string guid = files.File.Exists(metaPath)
                ? MetaGuid().Match(files.File.ReadAllText(metaPath)).Groups[1].Value : "";
            if (AppState.DeterministicGuid && files.File.Exists(path + ".meta")
                && MetaGuid().Match(files.File.ReadAllText(path + ".meta")) is { Success: true } match)
                guid = Patches.DeterministicGuidPatch.Derive(AppState.GuidSeed, "tmp-atlas",
                    FormattableString.Invariant($"{match.Groups[1].Value}/{i}")).ToString();
            else if (guid.Length != 32)
                guid = Guid.NewGuid().ToString("N");
            atlasGuids[i] = guid;
            atlasReferences.Add(Reference(2800000, guid, 3));
            writes[atlasPath] = atlas.EncodePng(i);
            writes[metaPath] = Encoding.UTF8.GetBytes(TextureMeta(guid, width, height));
        }

        int updatedMaterials = 0;
        foreach (var (materialPath, materialDocument, main, oldIndex) in FontMaterials(font, files, index, materials))
        {
            var properties = Map(materialDocument.Body, "m_SavedProperties");
            main.Children["m_Texture"] = Reference(2800000, atlasGuids[Math.Clamp(oldIndex, 0, atlasGuids.Length - 1)], 3);
            YamlNode floats = properties["m_Floats"];
            PropertyContainer(floats, "_TextureWidth").Children["_TextureWidth"] = Scalar(width);
            PropertyContainer(floats, "_TextureHeight").Children["_TextureHeight"] = Scalar(height);
            PropertyContainer(floats, "_GradientScale").Children["_GradientScale"] = Scalar(sdf ? spread : 1);
            TmpFontShaders.Rebind(path, materialDocument.Body, sdf, index, files, writes);
            writes[materialPath] = Encoding.UTF8.GetBytes(materialDocument.Save());
            updatedMaterials++;
        }
        if (updatedMaterials == 0)
            throw new InvalidDataException("No exported font material could be rebound to the regenerated atlas.");

        font.Children["m_GlyphTable"] = glyphTable;
        font.Children["m_CharacterTable"] = characterTable;
        font.Children["m_AtlasTextures"] = atlasReferences;
        font.Children["m_AtlasTextureIndex"] = Scalar(atlas.Pages.Count - 1);
        font.Children["m_AtlasWidth"] = Scalar(width);
        font.Children["m_AtlasHeight"] = Scalar(height);
        font.Children["m_AtlasPadding"] = Scalar(padding);
        // A full page is reserved so dynamic additions allocate a new page and cannot overwrite baked glyphs.
        font.Children["m_UsedGlyphRects"] = new YamlSequenceNode(Rect(0, 0, width, height));
        font.Children["m_FreeGlyphRects"] = new YamlSequenceNode();
        font.Children["m_IsMultiAtlasTexturesEnabled"] = Scalar(dynamic || atlas.Pages.Count > 1 ? 1 : 0);
        // TMP also clears dynamic data on editor exit. Our exported PNG pages are
        // persistent assets and must stay in sync with the baked glyph tables.
        if (dynamic) font.Children["m_ClearDynamicDataOnBuild"] = Scalar(0);
        font.Children["m_SourceFontFile"] = Reference(12800000, sourceGuid, 3);
        font.Children["m_SourceFontFileGUID"] = Scalar(sourceGuid);
        if (font.Children.TryGetValue("m_CreationSettings", out YamlNode? creation) && creation is YamlMappingNode settings)
            settings.Children["sourceFontFileGUID"] = Scalar(sourceGuid);
        if (font.Children.ContainsKey("atlas")) font.Children["atlas"] = Reference(2800000, atlasGuids[0], 3);
        writes[path] = Encoding.UTF8.GetBytes(document.Save());
        Commit(files, writes);
        Logger.Info(LogCategory.Export, $"[TMP] '{Path.GetFileName(path)}': {characterTable.Children.Count} characters, "
            + $"{atlas.Pages.Count} atlas page(s), {updatedMaterials} material(s), {missing.Count} unavailable characters.");
        return true;
    }

    private static IEnumerable<(string Path, UnityYaml Document, YamlMappingNode MainTexture, int AtlasIndex)> FontMaterials(
        YamlMappingNode font, FileSystem files, IReadOnlyDictionary<string, string> index, IEnumerable<string> materials)
    {
        if (font["m_AtlasTextures"] is not YamlSequenceNode atlases)
            throw new InvalidDataException("Expected a sequence of TMP atlas references.");
        // A filtered export uses the same missing-reference GUID for every omitted texture.
        // Only a real atlas can identify additional material presets.
        string missing = UnityGuid.MissingReference.ToString();
        string[] oldAtlases = atlases.Children.OfType<YamlMappingNode>()
            .Select(reference => Value(reference, "guid"))
            .Select(guid => guid.Equals(missing, StringComparison.OrdinalIgnoreCase)
                || guid == "00000000000000000000000000000000" ? "" : guid).ToArray();
        string? fontMaterial = ReferenceGuid(font, "m_Material");
        foreach (string materialPath in materials)
        {
            bool primary = fontMaterial is not null && index.GetValueOrDefault(fontMaterial) == materialPath;
            string materialText = files.File.ReadAllText(materialPath);
            if (!primary && !oldAtlases.Any(guid => guid.Length == 32
                && materialText.Contains(guid, StringComparison.OrdinalIgnoreCase)))
                continue;
            UnityYaml materialDocument = UnityYaml.Read(materialText);
            var properties = Map(materialDocument.Body, "m_SavedProperties");
            YamlMappingNode textures = PropertyContainer(properties["m_TexEnvs"], "_MainTex");
            if (!primary && !textures.Children.ContainsKey("_MainTex")) continue;
            YamlMappingNode main = Map(textures, "_MainTex");
            string? textureGuid = ReferenceGuid(main, "m_Texture");
            int oldIndex = textureGuid?.Length == 32 ? Array.IndexOf(oldAtlases, textureGuid) : -1;
            if (!primary && oldIndex < 0)
                continue;
            yield return (materialPath, materialDocument, main, oldIndex);
        }
    }

    private static void Commit(FileSystem files, Dictionary<string, byte[]> writes)
    {
        var originals = writes.Keys.ToDictionary(path => path, path => files.File.Exists(path) ? files.File.ReadAllBytes(path) : null);
        try
        {
            foreach ((string path, byte[] bytes) in writes)
            {
                files.Directory.Create(Path.GetDirectoryName(path)!);
                files.File.WriteAllBytes(path, bytes);
            }
        }
        catch
        {
            foreach ((string path, byte[]? bytes) in originals)
            {
                if (bytes is not null) files.File.WriteAllBytes(path, bytes);
                else if (files.File.Exists(path)) files.File.Delete(path);
            }
            throw;
        }
    }

    private static bool IsFont(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc";
    private static string Normalize(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    private static void AddCharacters(HashSet<uint> characters, string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
            if (!Rune.IsControl(rune)) characters.Add((uint)rune.Value);
    }
    internal static string Value(YamlMappingNode node, string key) => node.Children.TryGetValue(key, out YamlNode? value)
        && value is YamlScalarNode scalar ? scalar.Value ?? "" : "";
    private static int Number(YamlMappingNode node, string key, int fallback) =>
        double.TryParse(Value(node, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? checked((int)value) : fallback;
    private static string? ReferenceGuid(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(key, out YamlNode? value) && value is YamlMappingNode map ? Value(map, "guid") : null;
    private static YamlMappingNode Map(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(key, out YamlNode? value) && value is YamlMappingNode map
            ? map : throw new InvalidDataException($"Unsupported TMP YAML field '{key}'.");
    private static YamlMappingNode PropertyContainer(YamlNode table, string property)
    {
        if (table is YamlMappingNode map) return map;
        if (table is not YamlSequenceNode sequence)
            throw new InvalidDataException("Unsupported material property table.");
        var entry = sequence.Children.OfType<YamlMappingNode>().FirstOrDefault(node => node.Children.ContainsKey(property));
        if (entry is not null) return entry;
        entry = new YamlMappingNode();
        sequence.Add(entry);
        return entry;
    }
    private static YamlScalarNode Scalar<T>(T value) => new(Convert.ToString(value, CultureInfo.InvariantCulture));
    private static YamlMappingNode Rect(int x, int y, int width, int height) => new()
    {
        { "m_X", Scalar(x) }, { "m_Y", Scalar(y) }, { "m_Width", Scalar(width) }, { "m_Height", Scalar(height) },
    };
    private static YamlMappingNode Reference(long id, string guid, int type) => new()
    {
        Style = YamlDotNet.Core.Events.MappingStyle.Flow,
        Children = { { "fileID", Scalar(id) }, { "guid", Scalar(guid) }, { "type", Scalar(type) } },
    };

    private static string TextureMeta(string guid, int width, int height) => $$"""
        fileFormatVersion: 2
        guid: {{guid}}
        TextureImporter:
          serializedVersion: 13
          mipmaps:
            enableMipMap: 0
            sRGBTexture: 0
          isReadable: 1
          textureType: 0
          textureShape: 1
          alphaUsage: 1
          alphaIsTransparency: 0
          npotScale: 0
          maxTextureSize: {{Math.Max(width, height)}}
          textureSettings:
            filterMode: 1
            aniso: 1
            mipBias: 0
            wrapU: 1
            wrapV: 1
            wrapW: 1
          platformSettings:
          - serializedVersion: 3
            buildTarget: DefaultTexturePlatform
            maxTextureSize: {{Math.Max(width, height)}}
            textureFormat: -1
            textureCompression: 0
            compressionQuality: 100
            crunchedCompression: 0
            overridden: 0
        """;

    internal sealed class UnityYaml
    {
        private readonly string header;
        private readonly string remainingObjects;
        private readonly YamlStream yaml;
        public YamlMappingNode Body { get; }

        private UnityYaml(string header, string remainingObjects, YamlStream yaml)
        {
            this.header = header;
            this.remainingObjects = remainingObjects;
            this.yaml = yaml;
            Body = (YamlMappingNode)((YamlMappingNode)yaml.Documents[0].RootNode).Children.Single().Value;
        }

        public static UnityYaml Read(string text)
        {
            int marker = text.IndexOf("--- !u!", StringComparison.Ordinal);
            int start = marker < 0 ? -1 : text.IndexOf('\n', marker);
            if (start < 0)
                throw new InvalidDataException("Expected a Unity YAML object.");
            int nextObject = text.IndexOf("\n--- !u!", start, StringComparison.Ordinal);
            int end = nextObject < 0 ? text.Length : nextObject + 1;
            var yaml = new YamlStream();
            yaml.Load(new StringReader(text[(start + 1)..end]));
            return new(text[..(start + 1)], text[end..], yaml);
        }

        public string Save()
        {
            using StringWriter writer = new(CultureInfo.InvariantCulture);
            yaml.Save(writer, assignAnchors: false);
            string text = writer.ToString();
            if (text.EndsWith("..." + Environment.NewLine, StringComparison.Ordinal))
                text = text[..^(3 + Environment.NewLine.Length)];
            return header + text + remainingObjects;
        }
    }
}
