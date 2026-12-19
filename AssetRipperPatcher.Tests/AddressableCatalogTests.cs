using System.Text;
using System.Text.Json;
using AssetRipperPatcher.Addressables;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class AddressableCatalogTests
{
    [Test]
    public void ReadsCompactCatalogAddressesLabelsAndBundleDependencies()
    {
        byte[] keyData = WriteTable(writer =>
        {
            writer.Write(3);
            WriteKey(writer, "Level");
            WriteKey(writer, "Pack");
            WriteKey(writer, "场景");
        });
        byte[] bucketData = IntTable(3, 4, 1, 0, 14, 1, 1, 23, 1, 0);
        byte[] entryData = IntTable(2, 0, 0, 1, 0, -1, 0, 0, 1, 1, -1, 0, -1, 1, 1);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            m_LocatorId = "Test",
            m_KeyDataString = keyData,
            m_BucketDataString = bucketData,
            m_EntryDataString = entryData,
            m_InternalIds = new[] { "0#Level.unity", "{RuntimePath}/scenes.bundle" },
            m_InternalIdPrefixes = new[] { "Assets/Scenes/" },
            m_ProviderIds = new[] { "UnityEngine.ResourceManagement.ResourceProviders.SceneProvider",
                "UnityEngine.ResourceManagement.ResourceProviders.AssetBundleProvider" },
            m_resourceTypes = new[]
            {
                new { m_ClassName = "UnityEngine.ResourceManagement.ResourceProviders.SceneInstance" },
                new { m_ClassName = "UnityEngine.ResourceManagement.ResourceProviders.IAssetBundleResource" },
            },
        });

        AddressableCatalog catalog = JsonCatalogReader.Read(json);
        CatalogLocation scene = catalog.Locations[0];
        Assert.Multiple(() =>
        {
            Assert.That(scene.Address, Is.EqualTo("Level"));
            Assert.That(scene.InternalId, Is.EqualTo("Assets/Scenes/Level.unity"));
            Assert.That(scene.Keys.Select(key => key.Value), Is.EqualTo(new[] { "Level", "场景" }));
            Assert.That(catalog.Locations[1].IsBundle, Is.True);
            Assert.That(scene.GetBundlePaths(catalog.Locations.ToDictionary(location => location.Id)),
                Is.EqualTo(new[] { "{RuntimePath}/scenes.bundle" }));
        });
    }

    [TestCase(2u)]
    [TestCase(3u)]
    public void ReadsBinaryCatalogWithDynamicPathAndRejectsTruncation(uint version)
    {
        byte[] data = WriteTable(writer =>
        {
            writer.Write(new byte[32]);
            uint stringType = WriteString(writer, "System.String");
            uint type = WriteValues(writer, uint.MaxValue, stringType);
            uint address = WriteString(writer, "Level");
            uint remap = WriteValues(writer, address, 0);
            uint key = WriteValues(writer, type, remap);
            uint folder = WriteString(writer, "Assets");
            uint file = WriteString(writer, "Level.unity");
            uint prefix = WriteValues(writer, folder, uint.MaxValue);
            uint path = WriteValues(writer, file, prefix) | 0x40000000;
            uint provider = WriteString(writer, "SceneProvider");
            uint location = WriteValues(writer, address, path, provider, uint.MaxValue, 0, uint.MaxValue, uint.MaxValue);
            writer.Write(4u);
            uint offsets = WriteValues(writer, location);
            writer.Write(8u);
            uint keys = WriteValues(writer, key, offsets);
            writer.BaseStream.Position = 0;
            WriteValues(writer, 0x0de38942, version, keys, address);
        });

        CatalogLocation location = new BinaryCatalogReader(data).Read().Locations.Single();
        Assert.Multiple(() =>
        {
            Assert.That(location.Address, Is.EqualTo("Level"));
            Assert.That(location.InternalId, Is.EqualTo("Assets/Level.unity"));
            Assert.That(location.Keys.Single(), Is.EqualTo(new CatalogKey("System.String", "Level")));
        });
        Assert.Throws<InvalidDataException>(() => new BinaryCatalogReader(data[..^1]).Read());
    }

    private static void WriteKey(BinaryWriter writer, string value)
    {
        bool unicode = value.Any(character => character > 127);
        byte[] bytes = (unicode ? Encoding.Unicode : Encoding.ASCII).GetBytes(value);
        writer.Write((byte)(unicode ? 1 : 0));
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static uint WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        writer.Write(bytes.Length);
        uint offset = (uint)writer.BaseStream.Position;
        writer.Write(bytes);
        return offset;
    }

    private static uint WriteValues(BinaryWriter writer, params uint[] values)
    {
        uint offset = (uint)writer.BaseStream.Position;
        foreach (uint value in values)
        {
            writer.Write(value);
        }
        return offset;
    }

    private static byte[] IntTable(params int[] values) => WriteTable(writer =>
    {
        foreach (int value in values)
        {
            writer.Write(value);
        }
    });

    private static byte[] WriteTable(Action<BinaryWriter> write)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        write(writer);
        return stream.ToArray();
    }
}
