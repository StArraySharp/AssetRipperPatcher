using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AssetRipper.Assets;
using AssetRipper.Assets.Metadata;
using AssetRipper.Assets.Traversal;

namespace AssetRipperPatcher.Patches;

/// <summary>
/// Computes a fingerprint of the fields visited by an asset walk. The caller
/// resolves the ordered PPtr list in each asset's collection.
/// </summary>
internal class AssetFingerprintWalker : AssetWalker, IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly byte[] _buffer = new byte[4096];
    private int _used;

    /// <summary>走完一遍后的指纹；<see cref="Finish"/> 之前为空。</summary>
    public string Value { get; private set; } = "";

    /// <summary>记录到的引用（FileID + PathID），用于后续的一致性校验。</summary>
    public List<(int FileID, long PathID)> References { get; } = new();

    public override bool EnterAsset(IUnityAssetBase asset)
    {
        WriteTag(1);
        WriteString(asset.GetType().Name);
        return true;
    }

    public override void ExitAsset(IUnityAssetBase asset) => WriteTag(2);

    public override bool EnterField(IUnityAssetBase asset, string name)
    {
        WriteTag(3);
        WriteString(name);
        return true;
    }

    public override void ExitField(IUnityAssetBase asset, string name) => WriteTag(4);

    public override bool EnterList<T>(IReadOnlyList<T> list)
    {
        WriteTag(5);
        WriteInt(list.Count);
        return true;
    }

    public override void ExitList<T>(IReadOnlyList<T> list) => WriteTag(6);

    public override bool EnterDictionary<TKey, TValue>(IReadOnlyCollection<KeyValuePair<TKey, TValue>> dictionary)
    {
        WriteTag(7);
        WriteInt(dictionary.Count);
        return true;
    }

    public override void ExitDictionary<TKey, TValue>(IReadOnlyCollection<KeyValuePair<TKey, TValue>> dictionary)
        => WriteTag(8);

    public override bool EnterPair<TKey, TValue>(KeyValuePair<TKey, TValue> pair)
    {
        WriteTag(9);
        return true;
    }

    public override void ExitPair<TKey, TValue>(KeyValuePair<TKey, TValue> pair) => WriteTag(10);

    public override void VisitPrimitive<T>(T value)
    {
        WriteTag(11);
        WriteString(typeof(T).Name);
        switch (value)
        {
            case null:
                WriteTag(0);
                break;
            case string s:
                WriteString(s);
                break;
            case bool b:
                WriteTag(b ? (byte)1 : (byte)0);
                break;
            case byte[] bytes:
                WriteInt(bytes.Length);
                WriteBytes(bytes);
                break;
            case float number:
                WriteBits(BitConverter.SingleToUInt32Bits(number));
                break;
            case double number:
                WriteBits(BitConverter.DoubleToUInt64Bits(number));
                break;
            case byte or ushort or uint or ulong or char:
                WriteBits(Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case sbyte or short or int or long:
                WriteBits(unchecked((ulong)Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)));
                break;
            default:
                // 其它类型（UnityGuid、Hash128 等）走 ToString：它们都是值语义。
                WriteString(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
                break;
        }
    }

    /// <summary>
    /// A reference contributes only its presence, plus a record for the caller.
    ///
    /// <para>它的 FileID 是「当前文件内的序号」，同一份资源换一个文件就变；PathID 同理。
    /// 所以两者都不能进哈希，否则内容相同的两条资源永远算不到一起。</para>
    /// </summary>
    public override void VisitPPtr<TAsset>(PPtr<TAsset> pptr)
    {
        WriteTag(12);
        References.Add((pptr.FileID, pptr.PathID));
    }

    /// <summary>收尾并取出指纹。</summary>
    public string Finish()
    {
        Flush();
        Value = Convert.ToHexString(_hash.GetHashAndReset());
        return Value;
    }

    private void WriteTag(byte tag) => Reserve(1)[0] = tag;

    private void WriteInt(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(Reserve(sizeof(int)), value);
    }

    private void WriteBits(ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(Reserve(sizeof(ulong)), value);
    }

    private void WriteString(string value)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        WriteInt(length);
        if (length <= _buffer.Length)
        {
            Encoding.UTF8.GetBytes(value, Reserve(length));
        }
        else
        {
            WriteBytes(Encoding.UTF8.GetBytes(value));
        }
    }

    private Span<byte> Reserve(int length)
    {
        if (length > _buffer.Length - _used)
        {
            Flush();
        }
        Span<byte> destination = _buffer.AsSpan(_used, length);
        _used += length;
        return destination;
    }

    private void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length <= _buffer.Length)
        {
            bytes.CopyTo(Reserve(bytes.Length));
        }
        else
        {
            Flush();
            _hash.AppendData(bytes);
        }
    }

    private void Flush()
    {
        _hash.AppendData(_buffer.AsSpan(0, _used));
        _used = 0;
    }

    public void Dispose() => _hash.Dispose();
}
