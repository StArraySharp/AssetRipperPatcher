using AssetRipperPatcher.Preprocessing;

namespace SampleXorDecrypt;

/// <summary>
/// 预处理插件示例：文件前 N 字节与固定密钥循环 XOR，解密后出现 UnityFS 魔数。
///
/// <para><b>这是模板，不是可用解密器。</b>下面的密钥、魔数、产品名、公司名和
/// Unity 版本都是占位值。复制整个目录，把这几处换成目标游戏的真实值，
/// 否则 <see cref="CanProcess"/> 永远不会返回 true。</para>
///
/// <para>典型的真实流程（可参考游戏自带的 Python/JS 解密脚本）：</para>
/// <list type="number">
/// <item>只加密文件头若干字节：在 <see cref="CanProcess"/> 里用密钥试解前 N 字节，
/// 看是否出现 <c>UnityFS\0</c> 或其它已知魔数。</item>
/// <item>用 <see cref="PreprocessorGameContext.Matches"/> 锁定产品/公司/Unity 版本。</item>
/// <item>在 <see cref="Process"/> 里返回解密后的完整字节；不处理时返回 null。</item>
/// </list>
/// </summary>
public sealed class SampleXorDecryptPlugin : AssetPreprocessor
{
    /// <summary>示例密钥。真实插件里换成从游戏脚本/程序集里提取的密钥。</summary>
    private static readonly byte[] XorKey =
    [
        0x13, 0x37, 0x42, 0x99, 0xAB, 0xCD, 0xEF, 0x01,
        0x24, 0x68, 0x80, 0x0F, 0x5A, 0xC3, 0x7E, 0xB4,
    ];

    /// <summary>示例只异或前 64 字节。真实游戏常见的是 64/128/512 字节。</summary>
    private const int EncryptedHeadLength = 64;

    /// <summary>解密后应出现的明文魔数。示例用假魔数避免误伤真实文件。</summary>
    private static ReadOnlySpan<byte> ExpectedMagic => "SAMPLEX0"u8;

    public override string Name => "sample XOR decryptor";

    // ---- 适用范围（占位值，换成目标游戏）---------------------------------
    // 基类 IsCompatible 做「已知字段不匹配就拒绝」的宽松检查；
    // CanProcess 里的 context.Matches 再做一次失败关闭的严格检查。
    public override string? SupportedUnityVersion => "0000.0";
    public override string? SupportedProductName => "SampleProduct";
    public override string? SupportedCompanyName => "SampleCompany";

    public override bool CanProcess(
        string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context)
    {
        if (!context.Matches(
                unityVersionPrefix: SupportedUnityVersion,
                productName: SupportedProductName,
                companyName: SupportedCompanyName))
        {
            return false;
        }

        return IsEncryptedView(header);
    }

    public override byte[]? Process(
        string filePath, byte[] data, PreprocessorGameContext context)
    {
        if (!context.Matches(
                unityVersionPrefix: SupportedUnityVersion,
                productName: SupportedProductName,
                companyName: SupportedCompanyName))
        {
            return null;
        }

        // 已经是明文就不动。
        if (data.AsSpan().StartsWith(ExpectedMagic))
        {
            return null;
        }

        byte[] result = (byte[])data.Clone();
        int length = Math.Min(EncryptedHeadLength, result.Length);
        for (int i = 0; i < length; i++)
        {
            result[i] ^= XorKey[i % XorKey.Length];
        }
        return result;
    }

    /// <summary>在栈上试解文件头，避免为一次探测分配数组。</summary>
    private static bool IsEncryptedView(ReadOnlySpan<byte> header)
    {
        if (header.Length < ExpectedMagic.Length || header.StartsWith(ExpectedMagic))
        {
            return false;
        }

        Span<byte> probe = stackalloc byte[Math.Min(EncryptedHeadLength, header.Length)];
        for (int i = 0; i < probe.Length; i++)
        {
            probe[i] = (byte)(header[i] ^ XorKey[i % XorKey.Length]);
        }

        return probe.StartsWith(ExpectedMagic);
    }
}
