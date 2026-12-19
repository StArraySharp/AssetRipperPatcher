using AssetRipper.Import.Configuration;
using AssetRipper.Import.Structure;
using AssetRipper.Import.Structure.Platforms;
using AssetRipper.IO.Files;
using AssetRipper.IO.Files.BundleFiles;
using AssetRipper.IO.Files.BundleFiles.FileStream;
using AssetRipper.IO.Files.SerializedFiles;
using AssetRipper.IO.Files.Streams;
using AssetRipper.IO.Files.Streams.Smart;
using AssetRipper.Primitives;
using AssetRipperPatcher.Patching;
using AssetRipperPatcher.Preprocessing;

namespace AssetRipperPatcher.Patches;

/// <summary>
/// 预处理插件系统与 AssetRipper 读取流程之间的挂钩。
///
/// <para><b>为什么挂这几个点。</b>资源文件在 AssetRipper 里有两条进入路线：</para>
/// <list type="number">
/// <item>已经被平台结构收集、准备正式加载 → <see cref="SchemeReader.LoadFile(string, FileSystem)"/>。</item>
/// <item>在收集阶段靠文件头判断「是不是 bundle / serialized file」→
/// <see cref="BundleHeader.IsBundleHeader"/>、<see cref="SerializedFile.IsSerializedFile(string, FileSystem)"/>。
/// 加密文件头会让这两步直接把它排除，所以探测阶段也要询问插件。</item>
/// </list>
/// <para>另外，Unity 版本探测会绕过 <see cref="SchemeReader"/> 直接读
/// <c>globalgamemanagers</c> / <c>data.unity3d</c>，所以
/// <see cref="SerializedFile.FromFile"/> 与
/// <see cref="PlatformGameStructure"/> 的 bundle 版本读取也做了兜底。</para>
/// </summary>
internal static class PreprocessorPatch
{
    /// <summary>
    /// 导入开始时探测游戏身份，供插件按 Unity 版本 / 产品名 / 厂商名自行限制。
    /// 这个前缀发生在平台探测之前，所以桌面版只靠目录结构、app.info 和
    /// UnityPlayer.dll 版本；加密的 globalgamemanagers 解析失败时字段留空即可。
    /// </summary>
    [PatchMethod(typeof(GameStructure), nameof(GameStructure.Load), PatchType = PatchType.Prefix)]
    public static void CaptureContextFromPaths(
        IEnumerable<string> paths, FileSystem fileSystem, CoreConfiguration configuration)
    {
        AssetPreprocessorRegistry.SetGameContext(
            PreprocessorGameContextResolver.Discover(
                paths, fileSystem, AssetPreprocessorRegistry.SetGameContext));
    }

    /// <summary>
    /// 平台结构建立后补充统一的 <c>Name</c> / <c>Version</c> / <c>GameDataPath</c>。
    /// Android/iOS 的版本号就是在平台结构构造阶段从 <c>globalgamemanagers</c> 读出来的，
    /// 此时才拿得到。
    /// </summary>
    [PatchMethod(typeof(GameStructure), "InitializeGameCollection", PatchType = PatchType.Prefix)]
    public static void CaptureContextFromPlatform(
        UnityVersion defaultVersion, UnityVersion targetVersion, GameStructure __instance)
    {
        AssetPreprocessorRegistry.SetGameContext(
            PreprocessorGameContextResolver.WithPlatform(
                AssetPreprocessorRegistry.Context,
                __instance.PlatformStructure ?? __instance.MixedStructure));
    }

    /// <summary>
    /// 正式加载：插件能处理时，用解密后的字节替代原文件流，再交给原来的格式选择逻辑。
    /// </summary>
    [PatchMethod(typeof(SchemeReader), nameof(SchemeReader.LoadFile), PatchType = PatchType.Prefix)]
    public static bool LoadPreprocessedFile(string filePath, FileSystem fileSystem, ref FileBase __result)
    {
        if (!AssetPreprocessorRegistry.TryPreprocess(filePath, fileSystem, out byte[] data))
        {
            return true;
        }

        __result = SchemeReader.ReadFile(
            data,
            MultiFileStream.GetFilePath(filePath),
            MultiFileStream.GetFileName(filePath));
        return false;
    }

    /// <summary>
    /// StreamingAssets 扫描：加密 bundle 的魔数不可见时，由插件的 CanProcess 决定它是不是 bundle。
    /// 插件只应在确实能解密成 AssetRipper 可识别格式时返回 true。
    /// <see cref="BundleHeader.IsBundleHeader(string, FileSystem)"/> 与内部使用的
    /// <c>IsBundleHeader(EndianReader, string)</c> 重载：后者按排序规则排在 [0]，
    /// 这里挂的是带路径的 [1]。
    /// </summary>
    [PatchMethod(typeof(BundleHeader), nameof(BundleHeader.IsBundleHeader),
        OverrideIndex = 1, PatchType = PatchType.Prefix)]
    public static bool IsPreprocessedBundle(string path, FileSystem fileSystem, ref bool __result)
    {
        if (!AssetPreprocessorRegistry.CouldPreprocess(path, fileSystem))
        {
            return true;
        }

        __result = true;
        return false;
    }

    /// <summary>
    /// 按文件头收集 serialized file 的平台（例如 Android）同样需要识别加密文件。
    /// <see cref="SerializedFile.IsSerializedFile(string, FileSystem)"/> 与
    /// <see cref="SerializedFile.IsSerializedFile(Stream)"/> 重载：后者排在候选集 [0]，
    /// 这里挂的是带路径的 [1]。
    /// </summary>
    [PatchMethod(typeof(SerializedFile), nameof(SerializedFile.IsSerializedFile),
        OverrideIndex = 1, PatchType = PatchType.Prefix)]
    public static bool IsPreprocessedSerializedFile(string filePath, FileSystem fileSystem, ref bool __result)
    {
        if (!AssetPreprocessorRegistry.CouldPreprocess(filePath, fileSystem))
        {
            return true;
        }

        __result = true;
        return false;
    }

    /// <summary>
    /// 版本探测会绕过 <see cref="SchemeReader"/> 直接调用 <see cref="SerializedFile.FromFile"/>，
    /// 对加密的 <c>globalgamemanagers</c> 需要在这里解密后再解析。
    /// </summary>
    [PatchMethod(typeof(SerializedFile), nameof(SerializedFile.FromFile), PatchType = PatchType.Prefix)]
    public static bool FromPreprocessedFile(string filePath, FileSystem fileSystem, ref SerializedFile __result)
    {
        if (!AssetPreprocessorRegistry.TryPreprocess(filePath, fileSystem, out byte[] data))
        {
            return true;
        }

        SmartStream stream = SmartStream.CreateMemory(data, 0, data.Length, false);
        __result = SerializedFileScheme.Default.Read(stream, filePath, fileSystem.Path.GetFileName(filePath));
        return false;
    }

    /// <summary>
    /// 加密的 <c>data.unity3d</c>：从解密后的 FileStream bundle 头读取 Unity 版本。
    /// 基类方法是非虚的 protected，但 Harmony/注解系统按声明类型即可绑定。
    /// </summary>
    [PatchMethod(typeof(PlatformGameStructure), "GetUnityVersionFromBundleFile", PatchType = PatchType.Prefix)]
    public static bool VersionFromPreprocessedBundle(
        string filePath, PlatformGameStructure __instance, ref UnityVersion __result)
    {
        if (!AssetPreprocessorRegistry.TryPreprocess(filePath, __instance.FileSystem, out byte[] data))
        {
            return true;
        }

        using MemoryStream stream = new(data, writable: false);
        FileStreamBundleHeader header = new();
        header.Read(stream);
        __result = UnityVersion.Parse(header.UnityWebMinimumRevision);
        return false;
    }
}
