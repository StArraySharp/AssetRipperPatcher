using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AssetRipperPatcher.Addressables;

internal static class JsonCatalogReader
{
    public static AddressableCatalog Read(byte[] data)
    {
        using JsonDocument document = JsonDocument.Parse(data.AsMemory().Span.StartsWith("\uFEFF"u8) ? data.AsMemory(3) : data);
        JsonElement root = document.RootElement;
        byte[] keyData = ReadTable("m_KeyDataString");
        var buckets = new TableReader(ReadTable("m_BucketDataString"));
        var entries = new TableReader(ReadTable("m_EntryDataString"));
        string[] ids = ReadStrings("m_InternalIds");
        string[] providers = ReadStrings("m_ProviderIds");
        string[] prefixes = root.TryGetProperty("m_InternalIdPrefixes", out var prefixData)
            && prefixData.ValueKind == JsonValueKind.Array ? ReadStrings("m_InternalIdPrefixes") : [];
        string?[] types = root.GetProperty("m_resourceTypes").EnumerateArray()
            .Select(type => type.GetProperty("m_ClassName").GetString()).ToArray();

        int locationCount = entries.ReadCount(7 * sizeof(int));
        int keyCount = buckets.ReadCount(2 * sizeof(int));
        if (keyCount != BinaryPrimitives.ReadInt32LittleEndian(keyData))
        {
            throw new InvalidDataException("Catalog bucket and key counts differ.");
        }
        CatalogKey[] keys = new CatalogKey[keyCount];
        uint[][] keyLocations = new uint[keyCount][];
        for (int i = 0; i < keyCount; i++)
        {
            int offset = buckets.ReadInt();
            if (offset < sizeof(int) || offset >= keyData.Length)
            {
                throw new InvalidDataException("Catalog key offset is out of bounds.");
            }
            keys[i] = ReadKey(keyData.AsSpan(offset));
            uint[] targets = new uint[buckets.ReadCount(sizeof(int))];
            for (int j = 0; j < targets.Length; j++)
            {
                int target = buckets.ReadInt();
                if ((uint)target >= (uint)locationCount)
                {
                    throw new InvalidDataException("Catalog location index is out of bounds.");
                }
                targets[j] = (uint)target;
            }
            keyLocations[i] = targets;
        }

        CatalogLocation[] locations = new CatalogLocation[locationCount];
        for (int i = 0; i < locationCount; i++)
        {
            string id = ExpandInternalId(ids[entries.ReadInt()], prefixes);
            string provider = providers[entries.ReadInt()];
            int dependency = entries.ReadInt();
            entries.ReadInt(); // Dependency hash
            entries.ReadInt(); // Provider-specific extra data
            string address = keys[entries.ReadInt()].Value;
            string? type = types[entries.ReadInt()];
            locations[i] = new((uint)i, address, id, provider, type,
                dependency < 0 ? [] : keyLocations[dependency]);
        }
        for (int i = 0; i < keys.Length; i++)
        {
            foreach (uint target in keyLocations[i])
            {
                locations[target].Keys.Add(keys[i]);
            }
        }
        return new("Compact JSON", root.TryGetProperty("m_LocatorId", out var locator) ? locator.GetString() : null, locations);

        byte[] ReadTable(string name) => root.GetProperty(name).GetBytesFromBase64();
        string[] ReadStrings(string name) => root.GetProperty(name).EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
    }

    private static string ExpandInternalId(string value, string[] prefixes)
    {
        int separator = value.LastIndexOf('#');
        return prefixes.Length > 0 && separator > 0
            && int.TryParse(value.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int prefix)
            ? prefixes[prefix] + value[(separator + 1)..]
            : value;
    }

    private static CatalogKey ReadKey(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> value = data[1..];
        return data[0] switch
        {
            0 => new("System.String", Encoding.ASCII.GetString(value.Slice(4, BinaryPrimitives.ReadInt32LittleEndian(value)))),
            1 => new("System.String", Encoding.Unicode.GetString(value.Slice(4, BinaryPrimitives.ReadInt32LittleEndian(value)))),
            2 => new("System.UInt16", BinaryPrimitives.ReadUInt16LittleEndian(value).ToString(CultureInfo.InvariantCulture)),
            3 => new("System.UInt32", BinaryPrimitives.ReadUInt32LittleEndian(value).ToString(CultureInfo.InvariantCulture)),
            4 => new("System.Int32", BinaryPrimitives.ReadInt32LittleEndian(value).ToString(CultureInfo.InvariantCulture)),
            5 => new("UnityEngine.Hash128", Encoding.ASCII.GetString(value.Slice(1, value[0]))),
            6 => new("System.Type", Convert.ToHexStringLower(value.Slice(1, value[0]))),
            var kind => throw new InvalidDataException($"Unsupported JSON catalog key type {kind}."),
        };
    }

    private ref struct TableReader(ReadOnlySpan<byte> remaining)
    {
        private ReadOnlySpan<byte> remaining = remaining;

        public int ReadInt()
        {
            int value = BinaryPrimitives.ReadInt32LittleEndian(remaining);
            remaining = remaining[4..];
            return value;
        }

        public int ReadCount(int minimumRecordSize)
        {
            int count = ReadInt();
            if (count < 0 || count > remaining.Length / minimumRecordSize)
            {
                throw new InvalidDataException("Invalid catalog table count.");
            }
            return count;
        }
    }
}
