using System.Buffers.Binary;
using AssetRipper.IO.Endian;
using AssetRipperPatcher.Patches;
using NUnit.Framework;
using YamlDotNet.RepresentationModel;

namespace AssetRipperPatcher.Tests;

public class PlayerSettingsTests
{
    [TestCase(1, 30, 15, true)]
    [TestCase(0, 60, 30, true)]
    [TestCase(1, 0, 0, false)]
    [TestCase(1, 15, 30, false)]
    [TestCase(3, 60, 30, false)]
    public void ThermalSettingsAdvanceOnlyOnAValidLayout(int enabled, int serious, int critical, bool valid)
    {
        byte[] bytes = new byte[20];
        bytes[4] = (byte)enabled;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), serious);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), critical);
        var reader = new EndianSpanReader(bytes, EndianType.LittleEndian) { Position = 4 };
        bool result = TypeTreeReadPatch.TrySkipThermalSettings(ref reader);
        Assert.That(result, Is.EqualTo(valid));
        Assert.That(reader.Position, Is.EqualTo(valid ? 16 : 4));
    }

    [Test]
    public void AppInfoOnlyFillsMissingNamesAndQuotesYaml()
    {
        const string input = "PlayerSettings:\r\n  companyName: \r\n  productName: Saved\r\n  bundleVersion: 1.0\r\n";
        string text = PlayerSettingsPatch.FillNames(input, "Studio: #1", "Other");
        Assert.That(text, Is.EqualTo(input.Replace("companyName: ", "companyName: \"Studio: #1\"")));
        Assert.That(PlayerSettingsPatch.FillNames(text, "Another", null), Is.EqualTo(text));
    }

    [Test]
    public void IconPngAndMetaAreLinkedFromTheDefaultSlot()
    {
        byte[] dib = new byte[56];
        dib[0] = 40;
        dib[4] = 2;
        dib[8] = 4;
        dib[12] = 1;
        dib[14] = 32;
        dib[43] = 255;
        Assert.That(PlayerSettingsPatch.DecodeIcon(dib[..50], 2), Is.Null);
        Assert.That(PlayerSettingsPatch.DecodeIcon(dib, 3), Is.Null);
        byte[] png = PlayerSettingsPatch.DecodeIcon(dib, 2)!;
        Assert.That(png.Take(4), Is.EqualTo(new byte[] { 137, 80, 78, 71 }));
        Assert.That(PlayerSettingsPatch.DecodeIcon(png, 2), Is.SameAs(png));
        string directory = Directory.CreateTempSubdirectory("player-icon-").FullName;
        try
        {
            const string original = "PlayerSettings:\n  m_BuildTargetIcons: []\n  m_BuildTargetPlatformIcons: []\n";
            string text = PlayerSettingsPatch.InstallIcon(original, directory, png);
            var yaml = new YamlStream();
            yaml.Load(new StringReader(text));
            var settings = yaml.Documents[0].RootNode["PlayerSettings"];
            var icon = settings["m_BuildTargetIcons"][0]["m_Icons"][0]["m_Icon"];
            string path = Path.Join(directory, "AssetRipperPatcher", "ApplicationIcon.png");
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(png));
            Assert.That(icon["fileID"].ToString(), Is.EqualTo("2800000"));
            Assert.That(File.ReadAllText(path + ".meta"), Does.Contain("guid: " + icon["guid"]));
            Assert.That(PlayerSettingsPatch.InstallIcon(text, directory, png), Is.EqualTo(text));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
