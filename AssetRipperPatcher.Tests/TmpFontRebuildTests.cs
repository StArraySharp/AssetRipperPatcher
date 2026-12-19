using System.IO.Compression;
using AssetRipper.IO.Files;
using AssetRipperPatcher.Fonts;
using NUnit.Framework;
using YamlDotNet.RepresentationModel;

namespace AssetRipperPatcher.Tests;

public class TmpFontRebuildTests
{
    [Test]
    public void RebindsStandardShaderWithoutRebuildingSourceLessFallbackHost()
    {
        string workspace = Directory.CreateTempSubdirectory("TmpFallback-").FullName;
        try
        {
            string root = Directory.CreateDirectory(Path.Join(workspace, "Assets")).FullName;
            const string atlas = "11111111111111111111111111111111";
            const string shader = "22222222222222222222222222222222";
            const string custom = "33333333333333333333333333333333";
            const string material = "44444444444444444444444444444444";
            string font = Path.Join(root, "Bold.asset");
            string original = $$"""
                --- !u!114 &11400000
                MonoBehaviour:
                  m_Name: Bold
                  m_FaceInfo: {m_FamilyName: Source Han Sans}
                  m_SourceFontFile: {fileID: 0}
                  m_Material: {fileID: 2100000, guid: {{material}}, type: 2}
                  m_AtlasTextures:
                  - {fileID: 2800000, guid: {{atlas}}, type: 3}
                  m_CharacterTable: [{m_Unicode: 45}, {m_Unicode: 95}]
                  m_FallbackFontAssetTable:
                  - {fileID: 11400000, guid: 55555555555555555555555555555555, type: 2}
                """;
            File.WriteAllText(font, original);
            File.WriteAllText(Path.Join(root, "TMP.shader"), "Shader \"TextMeshPro/Distance Field\" {}");
            File.WriteAllText(Path.Join(root, "TMP.shader.meta"), $"guid: {shader}\n");
            File.WriteAllText(Path.Join(root, "Custom.shader"), "Shader \"Game/Custom\" {}");
            File.WriteAllText(Path.Join(root, "Custom.shader.meta"), $"guid: {custom}\n");
            string preset = $$"""
                --- !u!21 &2100000
                Material:
                  m_Shader: {fileID: 4800000, guid: {{shader}}, type: 3}
                  m_SavedProperties:
                    m_TexEnvs:
                    - _MainTex:
                        m_Texture: {fileID: 2800000, guid: {{atlas}}, type: 3}
                    m_Floats:
                    - _GradientScale: 6
                """;
            File.WriteAllText(Path.Join(root, "Bold.mat"), preset);
            File.WriteAllText(Path.Join(root, "Bold.mat.meta"), $"guid: {material}\n");
            File.WriteAllText(Path.Join(root, "Shadow.mat"), preset);
            File.WriteAllText(Path.Join(root, "Custom.mat"), preset.Replace(shader, custom));
            File.WriteAllText(Path.Join(root, "Other.mat"), preset.Replace(atlas, material));

            TmpFontRebuilder.Rebuild(workspace, ["Assets/Bold.asset"], LocalFileSystem.Instance);
            string source = Path.Join(root, "AssetRipperPatcher", "TMP Shaders", "TMP_SDF.shader");
            string replacement = File.ReadLines(source + ".meta").Single(line => line.StartsWith("guid: "))[6..];
            Assert.That(File.ReadAllText(font), Is.EqualTo(original));
            Assert.That(File.ReadAllText(Path.Join(root, "Custom.mat")), Is.EqualTo(preset.Replace(shader, custom)));
            Assert.That(File.ReadAllText(Path.Join(root, "Other.mat")), Is.EqualTo(preset.Replace(atlas, material)));
            foreach (string name in new[] { "Bold.mat", "Shadow.mat" })
            {
                string saved = File.ReadAllText(Path.Join(root, name));
                Assert.That(saved, Does.Contain(replacement).And.Contain(atlas).And.Contain("_GradientScale: 6"));
            }
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RebuildsGlyphsAndMaterialsDuringExportAndRetainsFontIdentity(bool sequenceProperties)
    {
        string source = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (!File.Exists(source)) Assert.Ignore("An installed Arial font is required for this native rasterization test.");
        string workspace = Path.Join(Path.GetTempPath(), "TmpFontRebuildTests-" + Guid.NewGuid().ToString("N"));
        string root = Path.Join(workspace, "Assets");
        Directory.CreateDirectory(root);
        try
        {
            string font = Path.Join(root, "Font.asset");
            string material = Path.Join(root, "Font.mat");
            const string sourceGuid = "11111111111111111111111111111111";
            string atlasGuid = sequenceProperties ? AssetRipper.Primitives.UnityGuid.MissingReference.ToString()
                : "22222222222222222222222222222222";
            const string materialGuid = "33333333333333333333333333333333";
            string yaml = $$"""
                %YAML 1.1
                %TAG !u! tag:unity3d.com,2011:
                --- !u!114 &11400000
                MonoBehaviour:
                  m_Name: Font
                  m_Script: {fileID: 11500000, guid: 71c1514a6bd24e1e882cebbe1904ce04, type: 3}
                  m_FaceInfo:
                    m_PointSize: 32
                    m_FaceIndex: 0
                    m_FamilyName: Arial
                  m_SourceFontFile: {fileID: 12800000, guid: {{sourceGuid}}, type: 3}
                  m_Material: {fileID: 2100000, guid: {{materialGuid}}, type: 2}
                  m_AtlasTextures:
                  - {fileID: 2800000, guid: {{atlasGuid}}, type: 3}
                  m_GlyphTable: []
                  m_CharacterTable: []
                  m_AtlasWidth: 128
                  m_AtlasHeight: 128
                  m_AtlasPadding: 5
                  m_AtlasRenderMode: 4165
                  m_AtlasPopulationMode: 1
                  m_ClearDynamicDataOnBuild: 1
                  m_FallbackFontAssetTable:
                  - {fileID: 11400000, guid: 44444444444444444444444444444444, type: 2}
                """;
            File.WriteAllText(font, yaml);
            File.WriteAllText(font + ".meta", "guid: 55555555555555555555555555555555\n");
            File.WriteAllText(material, $$"""
                %YAML 1.1
                %TAG !u! tag:unity3d.com,2011:
                --- !u!21 &2100000
                Material:
                  m_Name: Font Material
                  m_Shader: {fileID: 4800000, guid: 66666666666666666666666666666666, type: 3}
                  m_SavedProperties:
                    m_TexEnvs:
                      _MainTex:
                        m_Texture: {fileID: 2800000, guid: {{atlasGuid}}, type: 3}
                    m_Floats:
                      _GradientScale: 99
                      _TextureWidth: 99
                      _TextureHeight: 99
                      _OutlineWidth: 0.2
                """);
            if (sequenceProperties)
            {
                string text = File.ReadAllText(material).Replace("      _MainTex:", "    - _MainTex:")
                    .Replace("      _GradientScale:", "    - _GradientScale:")
                    .Replace("      _TextureWidth:", "    - _TextureWidth:")
                    .Replace("      _TextureHeight:", "    - _TextureHeight:")
                    .Replace("      _OutlineWidth:", "    - _OutlineWidth:");
                File.WriteAllText(material, text);
            }
            var index = new Dictionary<string, string> { [sourceGuid] = source, [materialGuid] = material };
            string unrelated = Path.Join(root, "Unrelated.mat");
            string otherMaterial = sequenceProperties ? File.ReadAllText(material)
                : File.ReadAllText(material).Replace("_MainTex", "_OtherTex");
            File.WriteAllText(unrelated, otherMaterial);
            TmpFontRebuilder.RebuildFont(font, LocalFileSystem.Instance, index, [unrelated, material], new HashSet<uint> { 0xE9 });
            Assert.That(File.ReadAllText(unrelated), Is.EqualTo(otherMaterial));

            string rebuilt = File.ReadAllText(font);
            YamlMappingNode body = TmpFontRebuilder.UnityYaml.Read(rebuilt).Body;
            var glyphs = (YamlSequenceNode)body["m_GlyphTable"];
            var characters = (YamlSequenceNode)body["m_CharacterTable"];
            var atlases = (YamlSequenceNode)body["m_AtlasTextures"];
            var materialBody = TmpFontRebuilder.UnityYaml.Read(File.ReadAllText(material)).Body;
            YamlNode table = ((YamlMappingNode)materialBody["m_SavedProperties"])["m_Floats"];
            var floats = table is YamlMappingNode mapping ? mapping : new YamlMappingNode(
                ((YamlSequenceNode)table).Children.OfType<YamlMappingNode>().SelectMany(node => node.Children));
            Assert.Multiple(() =>
            {
                Assert.That(body["m_ClearDynamicDataOnBuild"].ToString(), Is.EqualTo("0"));
                Assert.That(body["m_AtlasPopulationMode"].ToString(), Is.EqualTo("1"));
                Assert.That(rebuilt, Does.StartWith("%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!114 &11400000\n"));
                Assert.That(File.ReadAllText(font + ".meta"), Is.EqualTo("guid: 55555555555555555555555555555555\n"));
                Assert.That(glyphs.Children.Count, Is.GreaterThan(90));
                Assert.That(characters.Children.OfType<YamlMappingNode>().Any(c => c["m_Unicode"].ToString() == "8230"), Is.True);
                Assert.That(characters.Children.OfType<YamlMappingNode>().Any(node => TmpFontRebuilder.Value(node, "m_Unicode") == "233"), Is.True);
                Assert.That(atlases.Children.Count, Is.GreaterThan(1));
                Assert.That(TmpFontRebuilder.Value(floats, "_GradientScale"), Is.EqualTo("6"));
                Assert.That(TmpFontRebuilder.Value(floats, "_OutlineWidth"), Is.EqualTo("0.2"));
                Assert.That(rebuilt, Does.Contain("44444444444444444444444444444444"));
                Assert.That(File.ReadAllText(material), Does.Not.Contain(atlasGuid));
                Assert.That(File.ReadAllText(material), Does.Not.Contain("66666666666666666666666666666666"));
                Assert.That(File.Exists(Path.Join(root, "AssetRipperPatcher", "TMP Shaders", "TMP_SDF.shader")), Is.True);
            });

            byte[] png = File.ReadAllBytes(Path.Join(root, "Font.rebuilt-atlas-0.png"));
            Assert.That(png.Take(8), Is.EqualTo(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
            var idat = new MemoryStream();
            for (int offset = 8; offset < png.Length;)
            {
                int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
                if (png.AsSpan(offset + 4, 4).SequenceEqual("IDAT"u8)) idat.Write(png, offset + 8, length);
                offset += length + 12;
            }
            idat.Position = 0;
            using var decompressed = new MemoryStream();
            using (var zlib = new ZLibStream(idat, CompressionMode.Decompress)) zlib.CopyTo(decompressed);
            byte[] pixels = decompressed.ToArray();
            Assert.That(pixels.Length, Is.EqualTo((128 * 4 + 1) * 128));
            Assert.That(pixels.Where((_, i) => i % 513 != 0 && (i % 513 - 1) % 4 == 3).Max(), Is.GreaterThan(128));

            string meta = File.ReadAllText(Path.Join(root, "Font.rebuilt-atlas-0.png.meta"));
            TmpFontRebuilder.RebuildFont(font, LocalFileSystem.Instance, index, [material], new HashSet<uint>());
            Assert.That(File.ReadAllText(Path.Join(root, "Font.rebuilt-atlas-0.png.meta")), Is.EqualTo(meta));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Test]
    public void PreservesEmbeddedObjectsWhenEditingThePrimaryFont()
    {
        const string embedded = "--- !u!28 &456\nTexture2D:\n  m_Name: Embedded Atlas\n  image data: 0102\n";
        string source = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!114 &11400000\nMonoBehaviour:\n  m_Name: Font\n" + embedded;
        var yaml = TmpFontRebuilder.UnityYaml.Read(source);
        yaml.Body.Children["m_Name"] = new YamlScalarNode("Rebuilt");
        string saved = yaml.Save();
        Assert.That(saved, Does.EndWith(embedded));
        Assert.That(TmpFontRebuilder.Value(TmpFontRebuilder.UnityYaml.Read(saved).Body, "m_Name"), Is.EqualTo("Rebuilt"));
    }

    [Test]
    public void AtlasPixelsUseTheSameBottomLeftCoordinatesAsGlyphRectangles()
    {
        var atlas = new TmpFontAtlas(8, 8);
        var glyph = new RasterGlyph(1, [1, 2, 3, 4, 5, 6], 2, 3, 0, 3, 2, 2, 3);
        PackedGlyph packed = atlas.Add(glyph);
        byte[] page = atlas.Pages[0];
        Assert.Multiple(() =>
        {
            Assert.That(page[(8 - 1 - packed.Y) * 8 + packed.X], Is.EqualTo(5));
            Assert.That(page[(8 - 1 - (packed.Y + 2)) * 8 + packed.X], Is.EqualTo(1));
        });
    }
}
