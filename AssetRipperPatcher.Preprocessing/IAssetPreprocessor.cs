namespace AssetRipperPatcher.Preprocessing;

/// <summary>
/// 当前导入的游戏身份信息，供插件自行限制适用范围。
///
/// <para>宿主会在导入开始时尽可能早地填充这些字段：优先从游戏目录名、
/// <c>&lt;Game&gt;_Data/app.info</c>（前两行分别是公司名和产品名）、
/// <c>UnityPlayer.dll</c> 的文件版本，以及平台结构里已经探测到的 Unity 版本读取。
/// 某些平台或加密方式下个别字段可能为 null。</para>
///
/// <para><b>建议。</b>插件应在 <see cref="IAssetPreprocessor.CanProcess"/> 里调用
/// <see cref="Matches"/>，把产品名、公司名、Unity 版本前缀都写死，避免同一个解密
/// 插件被别的游戏误触发。</para>
/// </summary>
public sealed class PreprocessorGameContext
{
    /// <summary>空上下文。所有字段为 null，通常只出现在测试或导入尚未开始的阶段。</summary>
    public static PreprocessorGameContext Empty { get; } = new();

    /// <summary>游戏名（通常来自 <c>&lt;Game&gt;_Data</c> 的目录名或可执行文件名）。</summary>
    public string? GameName { get; init; }

    /// <summary>产品名，通常来自 <c>app.info</c> 第二行。</summary>
    public string? ProductName { get; init; }

    /// <summary>公司/厂商名，通常来自 <c>app.info</c> 第一行。</summary>
    public string? CompanyName { get; init; }

    /// <summary>Unity 版本，例如 <c>2021.3.15</c> 或 <c>2021.3.15f1</c>。</summary>
    public string? UnityVersion { get; init; }

    /// <summary>游戏根目录（包含可执行文件 / <c>*_Data</c> 的那一层）。</summary>
    public string? RootPath { get; init; }

    /// <summary>数据目录，例如 <c>&lt;Game&gt;_Data</c> 或 Android 的 <c>assets/bin/Data</c>。</summary>
    public string? DataPath { get; init; }

    /// <summary>Unity 播放器或主程序路径（如果有）。</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>
    /// 严格匹配：传入的限制项必须能从上下文里确认一致，确认不了（字段为 null）时返回 false。
    /// 插件应把它作为 <see cref="IAssetPreprocessor.CanProcess"/> 的第一道判断。
    /// </summary>
    /// <param name="unityVersionPrefix">Unity 版本前缀，例如 <c>"2021.3"</c>。null 表示不限制。</param>
    /// <param name="productName">产品名（不区分大小写）。null 表示不限制。</param>
    /// <param name="companyName">公司名（不区分大小写）。null 表示不限制。</param>
    /// <param name="gameName">游戏目录名（不区分大小写）。null 表示不限制。</param>
    public bool Matches(
        string? unityVersionPrefix = null,
        string? productName = null,
        string? companyName = null,
        string? gameName = null)
    {
        if (!string.IsNullOrEmpty(unityVersionPrefix)
            && (string.IsNullOrEmpty(UnityVersion)
                || !UnityVersion.StartsWith(unityVersionPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(productName)
            && !string.Equals(ProductName, productName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(companyName)
            && !string.Equals(CompanyName, companyName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(gameName)
            && !string.Equals(GameName, gameName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}

/// <summary>
/// 一个在 AssetRipper 读取文件之前运行的预处理插件。
///
/// <para><b>典型用途。</b>某些游戏会把 <c>resources.assets</c>、<c>level0</c>、
/// <c>data.unity3d</c> 这类文件整体加密（XOR、AES、自定义异或表等），
/// AssetRipper 的格式探测看不到 Unity 的魔数，于是把它们当作未知资源或直接失败。
/// 插件可以在 <see cref="Process"/> 里解密，把原始字节交给 AssetRipper 继续解析。</para>
///
/// <para><b>调用顺序。</b>宿主先读取文件头（前 4 KB），对每个插件依次调用
/// <see cref="IsCompatible"/> 和 <see cref="CanProcess"/>；只有都返回 true 的插件
/// 才会收到完整文件内容。因此 <see cref="CanProcess"/> 必须很快，通常只比较
/// 文件扩展名、文件头魔数和 <see cref="PreprocessorGameContext"/> 里的游戏身份。</para>
///
/// <para><b>返回值。</b><see cref="Process"/> 返回 null 表示「这个文件我不处理」，
/// 宿主会继续询问下一个匹配的插件；返回非 null 则视为处理成功，宿主用返回的
/// 字节替代原文件内容。插件抛出的异常会被捕获并记录，不会让整个导入失败。</para>
///
/// <para><b>线程。</b>导入可能在后台线程执行，插件方法不保证在 UI 线程上调用。</para>
/// </summary>
public interface IAssetPreprocessor
{
    /// <summary>插件名，用于日志。</summary>
    string Name { get; }

    /// <summary>
    /// 排序权重，越大越先被询问。默认 0。多个插件都声明能处理同一个文件时，
    /// 按此值从大到小依次尝试，直到某个插件的 <see cref="Process"/> 返回非 null。
    /// </summary>
    int Priority => 0;

    /// <summary>
    /// 游戏级兼容性判断。宿主在每次导入时按已知的游戏身份调用一次（或每次探测时调用）。
    /// 返回 false 的插件不会看到任何文件。
    /// </summary>
    bool IsCompatible(PreprocessorGameContext context) => true;

    /// <summary>
    /// 快速判断是否能处理该文件。<paramref name="header"/> 是文件（或分卷文件合并后）
    /// 的前若干字节；文件很短时长度可能小于 4 KB。
    /// </summary>
    /// <param name="filePath">逻辑文件路径（分卷文件传入不带 <c>.splitN</c> 的路径）。</param>
    /// <param name="header">文件头字节。</param>
    /// <param name="context">当前游戏身份；可能只有部分字段可用。</param>
    bool CanProcess(string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context);

    /// <summary>
    /// 处理完整文件内容。返回解密后的字节数组；返回 null 表示不处理。
    /// 不得修改传入的 <paramref name="data"/>（宿主可能复用）。
    /// </summary>
    /// <param name="filePath">逻辑文件路径。</param>
    /// <param name="data">原始文件字节。</param>
    /// <param name="context">当前游戏身份。</param>
    byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context);
}

/// <summary>
/// 实现 <see cref="IAssetPreprocessor"/> 的便捷基类。
///
/// <para>除了重写 <see cref="CanProcess"/> / <see cref="Process"/>，还可以填
/// <see cref="SupportedUnityVersion"/>、<see cref="SupportedProductName"/>、
/// <see cref="SupportedCompanyName"/>。宿主会在 <see cref="IsCompatible"/> 里做
/// 一次「已知字段不匹配就拒绝」的检查；字段未知时放行，由插件在
/// <see cref="CanProcess"/> 里自行决定（建议配合
/// <see cref="PreprocessorGameContext.Matches"/> 做严格匹配）。</para>
/// </summary>
public abstract class AssetPreprocessor : IAssetPreprocessor
{
    /// <inheritdoc />
    public virtual string Name => GetType().Name;

    /// <inheritdoc />
    public virtual int Priority => 0;

    /// <summary>只允许该 Unity 版本前缀（例如 <c>"2021.3"</c>）；null 表示不限制。</summary>
    public virtual string? SupportedUnityVersion => null;

    /// <summary>只允许该产品名（不区分大小写）；null 表示不限制。</summary>
    public virtual string? SupportedProductName => null;

    /// <summary>只允许该公司/厂商名（不区分大小写）；null 表示不限制。</summary>
    public virtual string? SupportedCompanyName => null;

    /// <summary>只允许该游戏目录名（不区分大小写）；null 表示不限制。</summary>
    public virtual string? SupportedGameName => null;

    /// <inheritdoc />
    public virtual bool IsCompatible(PreprocessorGameContext context)
    {
        if (!string.IsNullOrEmpty(SupportedUnityVersion)
            && !string.IsNullOrEmpty(context.UnityVersion)
            && !context.UnityVersion.StartsWith(SupportedUnityVersion, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(SupportedProductName)
            && !string.IsNullOrEmpty(context.ProductName)
            && !string.Equals(context.ProductName, SupportedProductName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(SupportedCompanyName)
            && !string.IsNullOrEmpty(context.CompanyName)
            && !string.Equals(context.CompanyName, SupportedCompanyName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(SupportedGameName)
            && !string.IsNullOrEmpty(context.GameName)
            && !string.Equals(context.GameName, SupportedGameName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public abstract bool CanProcess(string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context);

    /// <inheritdoc />
    public abstract byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context);
}
