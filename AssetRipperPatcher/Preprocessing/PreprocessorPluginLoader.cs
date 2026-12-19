using System.Reflection;
using System.Runtime.Loader;
using AssetRipper.Import.Logging;

namespace AssetRipperPatcher.Preprocessing;

/// <summary>
/// 从目录/文件加载预处理插件 DLL。
///
/// <para><b>为什么要独立的 AssemblyLoadContext。</b>插件可能自带依赖项，而且不应该
/// 和宿主自己的类型互相污染。每个插件 DLL 一个上下文，依赖优先从插件所在目录解析。
/// 契约程序集（本命名空间所在的 <c>AssetRipperPatcher.Preprocessing.dll</c>）例外：
/// 它必须落回默认上下文，否则插件里的 <see cref="IAssetPreprocessor"/> 和宿主看到的
/// 会是两个不同的类型，<c>IsAssignableFrom</c> 永远为 false。</para>
/// </summary>
internal static class PreprocessorPluginLoader
{
    private const string ContractAssemblyName = "AssetRipperPatcher.Preprocessing";
    private const string HostAssemblyName = "AssetRipperPatcher";

    /// <summary>
    /// 加载一组路径（文件或目录）。目录的约定是「子目录 = 一个插件」：
    /// <c>PreprocessorsPlugins/xxxGameXORDecrypt/xxxGameXORDecrypt.dll</c>。
    /// 兼容两种额外写法：直接传插件 DLL，或直接传一个装有 DLL 的插件目录。
    /// </summary>
    public static IReadOnlyList<IAssetPreprocessor> LoadAll(IEnumerable<string> paths)
    {
        List<IAssetPreprocessor> plugins = new();
        HashSet<string> loadedFiles = new(StringComparer.OrdinalIgnoreCase);

        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            foreach (string dll in EnumeratePluginFiles(path))
            {
                if (!loadedFiles.Add(dll))
                {
                    continue;
                }

                try
                {
                    plugins.AddRange(LoadFromFile(dll));
                }
                catch (Exception ex)
                {
                    Logger.Warning(LogCategory.Import,
                        $"[Preprocessors] Failed to load '{dll}': {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        return Sort(plugins);
    }

    internal static IReadOnlyList<IAssetPreprocessor> LoadFromFile(string filePath)
    {
        string fullPath = Path.GetFullPath(filePath);
        PluginLoadContext context = new(fullPath);
        Assembly assembly = context.LoadFromAssemblyPath(fullPath);
        return LoadFromAssembly(assembly);
    }

    internal static IReadOnlyList<IAssetPreprocessor> LoadFromAssembly(Assembly assembly)
    {
        List<IAssetPreprocessor> plugins = new();
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
            foreach (Exception? loaderException in ex.LoaderExceptions)
            {
                if (loaderException is not null)
                {
                    Logger.Warning(LogCategory.Import,
                        $"[Preprocessors] Type load error in '{assembly.GetName().Name}': {loaderException.Message}");
                }
            }
        }

        foreach (Type? type in types)
        {
            if (type is null
                || type.IsAbstract
                || type.IsInterface
                || !typeof(IAssetPreprocessor).IsAssignableFrom(type))
            {
                continue;
            }

            try
            {
                object? instance = Activator.CreateInstance(type, nonPublic: true);
                if (instance is IAssetPreprocessor plugin)
                {
                    plugins.Add(plugin);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning(LogCategory.Import,
                    $"[Preprocessors] Cannot create '{type.FullName}': {ex.GetType().Name}: {ex.Message}");
            }
        }

        return plugins;
    }

    /// <summary>按 Priority 降序、Name 升序做确定性排序。</summary>
    internal static IReadOnlyList<IAssetPreprocessor> Sort(IEnumerable<IAssetPreprocessor> plugins)
    {
        return plugins
            .OrderByDescending(static p => SafePriority(p))
            .ThenBy(static p => SafeName(p), StringComparer.Ordinal)
            .ToArray();
    }

    internal static string SafeName(IAssetPreprocessor plugin)
    {
        try
        {
            return plugin.Name;
        }
        catch
        {
            return plugin.GetType().FullName ?? plugin.GetType().Name;
        }
    }

    private static int SafePriority(IAssetPreprocessor plugin)
    {
        try
        {
            return plugin.Priority;
        }
        catch
        {
            return 0;
        }
    }

    private static IEnumerable<string> EnumeratePluginFiles(string path)
    {
        if (File.Exists(path))
        {
            if (string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase)
                && !IsSharedAssemblyFile(path))
            {
                yield return Path.GetFullPath(path);
            }
            yield break;
        }

        if (!Directory.Exists(path))
        {
            Logger.Warning(LogCategory.Import, $"[Preprocessors] Plugin path not found: '{path}'");
            yield break;
        }

        // 约定一：每个子目录就是一个插件（xxxGameXORDecrypt/xxxGameXORDecrypt.dll）。
        foreach (string pluginDirectory in Directory.EnumerateDirectories(path).Order(StringComparer.OrdinalIgnoreCase))
        {
            bool found = false;
            foreach (string file in EnumerateDlls(pluginDirectory))
            {
                found = true;
                yield return file;
            }

            if (found)
            {
                Logger.Info(LogCategory.Import,
                    $"[Preprocessors] Plugin folder: '{Path.GetFileName(pluginDirectory)}'");
            }
        }

        // 兼容：直接把 DLL 丢在根目录、或 --preprocessor 指向单个插件目录。
        foreach (string file in EnumerateDlls(path))
        {
            yield return file;
        }
    }

    private static IEnumerable<string> EnumerateDlls(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            if (!IsSharedAssemblyFile(file))
            {
                yield return Path.GetFullPath(file);
            }
        }
    }

    /// <summary>目录里如果误放了宿主/契约的程序集，不要把它当插件加载。</summary>
    private static bool IsSharedAssemblyFile(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return string.Equals(name, ContractAssemblyName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, HostAssemblyName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _directory;

        public PluginLoadContext(string pluginPath)
            : base($"AssetPreprocessor:{Path.GetFileNameWithoutExtension(pluginPath)}:{Guid.NewGuid():N}", isCollectible: false)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
            _directory = Path.GetDirectoryName(pluginPath) ?? AppContext.BaseDirectory;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // 契约/宿主必须和默认上下文共享，否则类型身份不一致。
            if (string.Equals(assemblyName.Name, ContractAssemblyName, StringComparison.Ordinal)
                || string.Equals(assemblyName.Name, HostAssemblyName, StringComparison.Ordinal))
            {
                return null;
            }

            string? resolved = _resolver.ResolveAssemblyToPath(assemblyName);
            if (resolved is not null)
            {
                return LoadFromAssemblyPath(resolved);
            }

            // 插件常常只是把依赖 DLL 放在自己旁边，没有生成 .deps.json；
            // AssemblyDependencyResolver 此时解析不到，需要手动回退到同目录。
            if (assemblyName.Name is { Length: > 0 } name)
            {
                string candidate = Path.Join(_directory, name + ".dll");
                if (File.Exists(candidate))
                {
                    return LoadFromAssemblyPath(candidate);
                }
            }

            return null;
        }
    }
}
