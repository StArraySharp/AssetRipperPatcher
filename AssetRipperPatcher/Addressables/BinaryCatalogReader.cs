using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace AssetRipperPatcher.Addressables;

// Binary catalog versions 2 and 3 share the header, key and location layouts.
internal sealed class BinaryCatalogReader(byte[] data)
{
    private const uint Magic = 0x0de38942;
    private const uint NullOffset = uint.MaxValue;
    private const uint Unicode = 0x80000000;
    private const uint Dynamic = 0x40000000;
    private const uint OffsetMask = 0x3fffffff;
    private readonly Dictionary<(uint Offset, char Separator), string> strings = [];

    public AddressableCatalog Read()
    {
        if (ReadUInt(0) != Magic)
        {
            throw new InvalidDataException("Unrecognized binary catalog signature.");
        }
        uint version = ReadUInt(4);
        if (version is not (2 or 3))
        {
            throw new InvalidDataException($"Unsupported binary catalog version {version}.");
        }
        ReadOnlySpan<byte> table = ReadArray(ReadUInt(8), 8);
        Dictionary<uint, CatalogLocation> locations = [];
        Queue<uint> dependencies = new();
        for (int i = 0; i < table.Length; i += 8)
        {
            CatalogKey key = ReadKey(BinaryPrimitives.ReadUInt32LittleEndian(table[i..]));
            foreach (uint offset in ReadOffsets(BinaryPrimitives.ReadUInt32LittleEndian(table[(i + 4)..])))
            {
                GetLocation(offset).Keys.Add(key);
            }
        }
        while (dependencies.TryDequeue(out uint offset))
        {
            GetLocation(offset);
        }
        return new($"Binary v{version}", ReadString(ReadUInt(12)), locations.Values.ToArray());

        CatalogLocation GetLocation(uint offset)
        {
            if (locations.TryGetValue(offset, out CatalogLocation? existing))
            {
                return existing;
            }
            Slice(offset, 28);
            uint[] targets = ReadOffsets(ReadUInt(offset + 12));
            CatalogLocation location = new(offset, ReadString(ReadUInt(offset), '/'),
                ReadString(ReadUInt(offset + 4), '/') ?? "",
                ReadString(ReadUInt(offset + 8), '.') ?? "",
                ReadType(ReadUInt(offset + 24)), targets);
            locations.Add(offset, location);
            foreach (uint target in targets)
            {
                dependencies.Enqueue(target);
            }
            return location;
        }
    }

    private CatalogKey ReadKey(uint offset)
    {
        Slice(offset, 8);
        string type = ReadType(ReadUInt(offset)) ?? throw new InvalidDataException("Catalog key has no type.");
        uint value = ReadUInt(offset + 4);
        if (type == "System.String" && value != NullOffset)
        {
            Slice(value, 6);
        }
        string text = type switch
        {
            "System.String" when value == NullOffset => "",
            "System.String" => ReadString(ReadUInt(value), (char)BinaryPrimitives.ReadUInt16LittleEndian(Slice(value + 4, 2))) ?? "",
            "System.Int32" => unchecked((int)ReadUInt(value)).ToString(CultureInfo.InvariantCulture),
            "System.Int64" => BinaryPrimitives.ReadInt64LittleEndian(Slice(value, 8)).ToString(CultureInfo.InvariantCulture),
            "System.Boolean" => Slice(value, 1)[0] == 0 ? "false" : "true",
            "UnityEngine.Hash128" => Convert.ToHexStringLower(Slice(value, 16)),
            _ => throw new InvalidDataException($"Unsupported binary catalog key type '{type}'."),
        };
        return new(type, text);
    }

    private string? ReadType(uint offset)
    {
        return offset == NullOffset ? null : ReadString(BinaryPrimitives.ReadUInt32LittleEndian(Slice(offset, 8)[4..]), '.');
    }

    private string? ReadString(uint id, char separator = '\0')
    {
        if (id == NullOffset)
        {
            return null;
        }
        if (strings.TryGetValue((id, separator), out string? cached))
        {
            return cached;
        }
        string value;
        if ((id & Dynamic) == 0)
        {
            bool unicode = (id & Unicode) != 0;
            ReadOnlySpan<byte> bytes = ReadArray(id & OffsetMask, unicode ? 2u : 1u);
            value = (unicode ? Encoding.Unicode : Encoding.ASCII).GetString(bytes);
        }
        else
        {
            List<string> parts = [];
            HashSet<uint> visited = [];
            for (uint next = id; next != NullOffset;)
            {
                uint node = next & OffsetMask;
                uint part = ReadUInt(node);
                if (!visited.Add(node) || (part & Dynamic) != 0 || separator == '\0')
                {
                    throw new InvalidDataException("Invalid catalog string chain.");
                }
                parts.Add(ReadString(part) ?? "");
                next = ReadUInt(node + 4);
            }
            parts.Reverse();
            value = string.Join(separator, parts);
        }
        strings.Add((id, separator), value);
        return value;
    }

    private uint[] ReadOffsets(uint offset)
    {
        ReadOnlySpan<byte> bytes = ReadArray(offset, 4);
        uint[] offsets = new uint[bytes.Length / 4];
        for (int i = 0; i < offsets.Length; i++)
        {
            offsets[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(i * 4)..]);
        }
        return offsets;
    }

    private ReadOnlySpan<byte> ReadArray(uint offset, uint elementSize)
    {
        if (offset == NullOffset)
        {
            return [];
        }
        // BinaryStorageBuffer stores the byte length immediately before the array or string.
        uint size = ReadUInt(offset - 4);
        if (size % elementSize != 0)
        {
            throw new InvalidDataException("Invalid catalog array size.");
        }
        return Slice(offset, size);
    }

    private uint ReadUInt(uint offset) => BinaryPrimitives.ReadUInt32LittleEndian(Slice(offset, 4));

    private ReadOnlySpan<byte> Slice(uint offset, uint size)
    {
        if (offset > (uint)data.Length || size > (uint)data.Length - offset)
        {
            throw new InvalidDataException($"Catalog data is out of bounds at offset {offset}.");
        }
        return data.AsSpan((int)offset, (int)size);
    }
}
