using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.IO.Files.Streams;

namespace AssetRipperPatcher.Preprocessing;

/// <summary>
/// 已加载预处理器插件的注册表，以及「探测 → 解密」的统一入口。
///
/// <para><b>生命周期。</b>第一次需要处理文件时（<see cref="TryPreprocess"/> 或
/// <see cref="CouldPreprocess"/>）才扫描插件目录。插件 DLL 不支持热卸载；
/// 修改插件后重启程序即可。</para>
///
/// <para><b>探测与处理的区别。</b>格式探测阶段（判断一个文件是不是 bundle /
/// serialized file）只调用 <see cref="IAssetPreprocessor.CanProcess"/>，不读完整文件；
/// 真正加载时才读取完整内容并调用 <see cref="IAssetPreprocessor.Process"/>。</para>
/// </summary>
internal static class AssetPreprocessorRegistry
{
    /// <summary>
    /// 默认插件目录：程序目录下的 <c>PreprocessorsPlugins</c>。
    /// 其下每个子目录是一个插件，例如
    /// <c>PreprocessorsPlugins/xxxGameXORDecrypt/xxxGameXORDecrypt.dll</c>。
    /// </summary>
    public const string DirectoryName = "PreprocessorsPlugins";

    private const int HeaderSize = 4096;
    private static readonly object Gate = new();
    private static readonly HashSet<string> ReportedErrors = new(StringComparer.Ordinal);
    private static IReadOnlyList<IAssetPreprocessor>? _plugins;
    private static PreprocessorGameContext _context = PreprocessorGameContext.Empty;
    private static int _processedCount;

    public static string DefaultDirectory => Path.Join(LocalFileSystem.ExecutingDirectory, DirectoryName);

    public static bool Enabled => AppState.PreprocessorsEnabled;

    public static int ProcessedFileCount => Volatile.Read(ref _processedCount);

    /// <summary>当前导入的游戏身份，供插件自行限制适用范围。</summary>
    public static PreprocessorGameContext Context => Volatile.Read(ref _context);

    /// <summary>更新游戏身份。导入开始时由上下文补丁调用。</summary>
    public static void SetGameContext(PreprocessorGameContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Volatile.Write(ref _context, context);
    }

    public static IReadOnlyList<IAssetPreprocessor> Plugins
    {
        get
        {
            EnsureLoaded();
            return _plugins ?? [];
        }
    }

    /// <summary>
    /// 扫描默认目录以及命令行 <c>--preprocessor</c> 指定的路径。可重复调用，
    /// 但第一次成功之后不再重复扫描（避免每次读文件都去枚举目录）。
    /// 总开关关闭时不加载任何插件 DLL。
    /// </summary>
    public static void EnsureLoaded()
    {
        if (!Enabled || _plugins is not null)
        {
            return;
        }

        lock (Gate)
        {
            if (_plugins is not null)
            {
                return;
            }

            List<string> paths = [DefaultDirectory];
            paths.AddRange(AppState.PreprocessorPaths);

            _plugins = PreprocessorPluginLoader.LoadAll(paths);

            if (_plugins.Count == 0)
            {
                if (Directory.Exists(DefaultDirectory) || AppState.PreprocessorPaths.Count > 0)
                {
                    Logger.Info(LogCategory.Import,
                        $"[Preprocessors] No preprocessor plugins found (searched '{DefaultDirectory}').");
                }
            }
            else
            {
                string names = string.Join(", ", _plugins.Select(PreprocessorPluginLoader.SafeName));
                Logger.Info(LogCategory.Import,
                    $"[Preprocessors] Loaded {_plugins.Count} plugin(s): {names}");
            }
        }
    }

    /// <summary>强制重新扫描插件目录（测试或插件更新后使用）。</summary>
    public static void Reload()
    {
        lock (Gate)
        {
            _plugins = null;
            ReportedErrors.Clear();
            _processedCount = 0;
        }
        EnsureLoaded();
    }

    /// <summary>
    /// 判断某个文件是否可能被插件处理。只读取文件头，供格式探测阶段使用。
    /// </summary>
    public static bool CouldPreprocess(string filePath, FileSystem fileSystem)
    {
        if (!Enabled || Plugins.Count == 0)
        {
            return false;
        }

        return Probe(MultiFileStream.GetFilePath(filePath), fileSystem).Count > 0;
    }

    /// <summary>
    /// 尝试用插件解密一个文件。返回 false 表示没有插件处理（调用方应继续走原始流程）；
    /// 返回 true 时 <paramref name="data"/> 是解密后的完整内容。
    /// </summary>
    public static bool TryPreprocess(string filePath, FileSystem fileSystem, out byte[] data)
    {
        data = [];
        if (!Enabled || Plugins.Count == 0)
        {
            return false;
        }

        string logicalPath = MultiFileStream.GetFilePath(filePath);
        List<IAssetPreprocessor> candidates = Probe(logicalPath, fileSystem);
        if (candidates.Count == 0)
        {
            return false;
        }

        PreprocessorGameContext context = Context;
        byte[] original;
        try
        {
            original = ReadAllBytes(filePath, fileSystem);
        }
        catch (Exception ex)
        {
            ReportErrorOnce("read", logicalPath, ex);
            return false;
        }

        foreach (IAssetPreprocessor plugin in candidates)
        {
            string name = PreprocessorPluginLoader.SafeName(plugin);
            try
            {
                byte[]? processed = plugin.Process(logicalPath, original, context);
                if (processed is null)
                {
                    continue;
                }

                data = processed;
                Interlocked.Increment(ref _processedCount);
                Logger.Info(LogCategory.Import,
                    $"[Preprocessors] '{name}' processed '{logicalPath}' ({original.Length} -> {processed.Length} bytes)");
                return true;
            }
            catch (Exception ex)
            {
                ReportErrorOnce(name, logicalPath, ex);
            }
        }

        return false;
    }

    /// <summary>输出本次会话的统计，导出/导入结束时调用。</summary>
    public static void ReportSummary()
    {
        int count = ProcessedFileCount;
        if (count > 0)
        {
            Logger.Info(LogCategory.Import, $"[Preprocessors] Decrypted {count} file(s).");
        }
    }

    /// <summary>测试用：替换插件集合，不访问磁盘。</summary>
    internal static void ReplaceForTests(IEnumerable<IAssetPreprocessor> plugins)
    {
        lock (Gate)
        {
            _plugins = PreprocessorPluginLoader.Sort(plugins);
            _context = PreprocessorGameContext.Empty;
            ReportedErrors.Clear();
            _processedCount = 0;
        }
    }

    /// <summary>测试用：恢复成「未扫描」状态。</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _plugins = null;
            _context = PreprocessorGameContext.Empty;
            ReportedErrors.Clear();
            _processedCount = 0;
        }
    }

    private static List<IAssetPreprocessor> Probe(string filePath, FileSystem fileSystem)
    {
        byte[] buffer = new byte[HeaderSize];
        int length;
        try
        {
            using Stream stream = MultiFileStream.OpenRead(filePath, fileSystem);
            length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (Exception ex)
        {
            // 探测阶段读不到文件很常见（例如路径刚被删除），不要刷屏。
            ReportErrorOnce("probe", filePath, ex);
            return [];
        }

        List<IAssetPreprocessor> matches = new();
        PreprocessorGameContext context = Context;
        foreach (IAssetPreprocessor plugin in _plugins!)
        {
            try
            {
                if (!plugin.IsCompatible(context))
                {
                    continue;
                }

                if (plugin.CanProcess(filePath, buffer.AsSpan(0, length), context))
                {
                    matches.Add(plugin);
                }
            }
            catch (Exception ex)
            {
                ReportErrorOnce(PreprocessorPluginLoader.SafeName(plugin), filePath, ex);
            }
        }
        return matches;
    }

    private static byte[] ReadAllBytes(string filePath, FileSystem fileSystem)
    {
        using Stream stream = MultiFileStream.OpenRead(filePath, fileSystem);
        int length = checked((int)stream.Length);
        byte[] data = new byte[length];
        stream.ReadExactly(data);
        return data;
    }

    /// <summary>同一个插件对同一个错误只记一次，避免遍历几千个文件时刷屏。</summary>
    private static void ReportErrorOnce(string who, string filePath, Exception ex)
    {
        string key = $"{who}|{ex.GetType().Name}|{ex.Message}";
        bool first;
        lock (Gate)
        {
            first = ReportedErrors.Add(key);
        }

        if (first)
        {
            Logger.Warning(LogCategory.Import,
                $"[Preprocessors] {who} failed on '{filePath}': {ex.GetType().Name}: {ex.Message}");
        }
    }
}
