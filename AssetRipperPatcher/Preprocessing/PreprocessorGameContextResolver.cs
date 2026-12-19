using System.Diagnostics;
using System.Text.RegularExpressions;
using AssetRipper.Import.Structure.Platforms;
using AssetRipper.IO.Files;
using AssetRipper.IO.Files.SerializedFiles;

namespace AssetRipperPatcher.Preprocessing;

/// <summary>
/// 从游戏目录里尽量早地提取「游戏身份」，供插件按 Unity 版本 / 产品名 / 厂商名
/// 自行限制适用范围。
///
/// <para><b>数据来源。</b>桌面版优先读取 <c>&lt;Game&gt;_Data/app.info</c>
/// （第一行公司名、第二行产品名）、<c>UnityPlayer.dll</c> 的文件版本，以及
/// <c>globalgamemanagers</c> 的 SerializedFile 版本。Android/iOS 等平台在
/// <c>PlatformGameStructure</c> 构造完成后再补充 <see cref="PlatformGameStructure.Version"/>
/// 和 <c>GameDataPath</c>。</para>
///
/// <para>任何一步失败都只是让对应字段保持 null，不能影响正常导入。</para>
/// </summary>
internal static partial class PreprocessorGameContextResolver
{
    private static readonly string[] DataDirectorySuffixes = ["_Data"];

    public static PreprocessorGameContext Discover(
        IEnumerable<string> paths, FileSystem fileSystem, Action<PreprocessorGameContext>? publish = null)
    {
        string? dataPath = null;
        string? rootPath = null;

        foreach (string path in paths)
        {
            if (TryFindDataDirectory(path, fileSystem, out string? foundData, out string? foundRoot))
            {
                dataPath = foundData;
                rootPath = foundRoot;
                break;
            }
        }

        return Create(
            gameName: null,
            rootPath,
            dataPath,
            fileSystem,
            fallback: PreprocessorGameContext.Empty,
            publish);
    }

    public static PreprocessorGameContext WithPlatform(
        PreprocessorGameContext fallback, PlatformGameStructure? structure)
    {
        if (structure is null)
        {
            return fallback;
        }

        return Create(
            structure.Name,
            structure.RootPath ?? fallback.RootPath,
            structure.GameDataPath ?? fallback.DataPath,
            structure.FileSystem,
            fallback,
            publish: null,
            structure.Version?.ToString(),
            structure.UnityPlayerPath ?? fallback.ExecutablePath);
    }

    private static PreprocessorGameContext Create(
        string? gameName,
        string? rootPath,
        string? dataPath,
        FileSystem fileSystem,
        PreprocessorGameContext fallback,
        Action<PreprocessorGameContext>? publish,
        string? knownVersion = null,
        string? executablePath = null)
    {
        (string? companyName, string? productName) = dataPath is null
            ? (fallback.CompanyName, fallback.ProductName)
            : ReadAppInfo(dataPath, fileSystem);

        string? knownOrBinaryVersion = knownVersion;
        if (string.IsNullOrEmpty(knownOrBinaryVersion))
        {
            knownOrBinaryVersion = fallback.UnityVersion;
        }
        if (string.IsNullOrEmpty(knownOrBinaryVersion) && rootPath is not null)
        {
            knownOrBinaryVersion = TryReadPlayerVersion(rootPath, fileSystem);
        }

        PreprocessorGameContext basic = new()
        {
            GameName = gameName ?? fallback.GameName ?? DeriveGameName(dataPath, rootPath, fileSystem),
            ProductName = productName ?? fallback.ProductName,
            CompanyName = companyName ?? fallback.CompanyName,
            UnityVersion = knownOrBinaryVersion,
            RootPath = rootPath ?? fallback.RootPath,
            DataPath = dataPath ?? fallback.DataPath,
            ExecutablePath = executablePath ?? fallback.ExecutablePath,
        };

        // 先发布不含 SerializedFile 版本的上下文：读取 globalgamemanagers 时可能触发
        // 插件解密，插件需要看到「当前是哪个游戏」，否则会沿用上一款游戏的上下文。
        publish?.Invoke(basic);

        string? unityVersion = knownVersion;
        if (string.IsNullOrEmpty(unityVersion) && dataPath is not null)
        {
            unityVersion = TryReadSerializedVersion(dataPath, fileSystem);
        }
        unityVersion ??= knownOrBinaryVersion;

        return string.Equals(unityVersion, basic.UnityVersion, StringComparison.Ordinal)
            ? basic
            : new PreprocessorGameContext
            {
                GameName = basic.GameName,
                ProductName = basic.ProductName,
                CompanyName = basic.CompanyName,
                UnityVersion = unityVersion,
                RootPath = basic.RootPath,
                DataPath = basic.DataPath,
                ExecutablePath = basic.ExecutablePath,
            };
    }

    /// <summary>
    /// 在输入路径附近找数据目录：桌面版 <c>xxx_Data</c>，Android 解包后的
    /// <c>assets/bin/Data</c>。
    /// </summary>
    private static bool TryFindDataDirectory(
        string path, FileSystem fileSystem, out string? dataPath, out string? rootPath)
    {
        dataPath = null;
        rootPath = null;

        string? directory = fileSystem.Directory.Exists(path)
            ? path
            : fileSystem.Path.GetDirectoryName(path);

        for (int depth = 0; depth < 5 && !string.IsNullOrEmpty(directory); depth++)
        {
            string name = fileSystem.Path.GetFileName(directory);

            if (DataDirectorySuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
            {
                dataPath = directory;
                rootPath = fileSystem.Path.GetDirectoryName(directory);
                return true;
            }

            string androidData = fileSystem.Path.Join(directory, "assets", "bin", "Data");
            if (fileSystem.Directory.Exists(androidData))
            {
                dataPath = androidData;
                rootPath = directory;
                return true;
            }

            try
            {
                foreach (string subDirectory in fileSystem.Directory.EnumerateDirectories(directory))
                {
                    string subName = fileSystem.Path.GetFileName(subDirectory);
                    if (DataDirectorySuffixes.Any(suffix => subName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                    {
                        dataPath = subDirectory;
                        rootPath = directory;
                        return true;
                    }
                }
            }
            catch
            {
                // 目录不可枚举时继续向上找。
            }

            string? parent = fileSystem.Path.GetDirectoryName(directory);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, directory, StringComparison.Ordinal))
            {
                break;
            }
            directory = parent;
        }

        return false;
    }

    internal static (string? CompanyName, string? ProductName) ReadAppInfo(string dataPath, FileSystem fileSystem)
    {
        try
        {
            string path = fileSystem.Path.Join(dataPath, "app.info");
            if (!fileSystem.File.Exists(path))
            {
                return (null, null);
            }

            string[] lines = fileSystem.File.ReadAllText(path)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n');

            string? company = lines.Length > 0 ? Normalize(lines[0]) : null;
            string? product = lines.Length > 1 ? Normalize(lines[1]) : null;
            return (company, product);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string? Normalize(string value)
    {
        string trimmed = value.Trim().TrimStart('\uFEFF');
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string? TryReadSerializedVersion(string dataPath, FileSystem fileSystem)
    {
        string path = fileSystem.Path.Join(dataPath, "globalgamemanagers");
        if (!fileSystem.File.Exists(path))
        {
            return null;
        }

        try
        {
            return SerializedFile.FromFile(path, fileSystem).Version.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static string? TryReadPlayerVersion(string rootPath, FileSystem fileSystem)
    {
        foreach (string name in new[] { "UnityPlayer.dll", "GameAssembly.dll" })
        {
            string path = fileSystem.Path.Join(rootPath, name);
            if (fileSystem.File.Exists(path))
            {
                string? version = ReadFileVersion(path);
                if (version is not null)
                {
                    return version;
                }
            }
        }

        try
        {
            foreach (string file in fileSystem.Directory.EnumerateFiles(rootPath, "*.exe"))
            {
                string? version = ReadFileVersion(file);
                if (version is not null)
                {
                    return version;
                }
            }
        }
        catch
        {
            // 找不到可执行文件不影响导入。
        }

        return null;
    }

    private static string? ReadFileVersion(string path)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(System.IO.Path.GetFullPath(path));
            string? candidate = info.ProductVersion ?? info.FileVersion;
            if (string.IsNullOrEmpty(candidate))
            {
                return null;
            }

            Match match = VersionPattern().Match(candidate);
            return match.Success
                ? $"{match.Groups[1].Value}.{match.Groups[2].Value}.{match.Groups[3].Value}"
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? DeriveGameName(string? dataPath, string? rootPath, FileSystem fileSystem)
    {
        if (!string.IsNullOrEmpty(dataPath))
        {
            string name = fileSystem.Path.GetFileName(dataPath);
            foreach (string suffix in DataDirectorySuffixes)
            {
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return name[..^suffix.Length];
                }
            }
        }

        if (!string.IsNullOrEmpty(rootPath))
        {
            return fileSystem.Path.GetFileName(rootPath);
        }

        return null;
    }

    [GeneratedRegex(@"(\d+)\.(\d+)\.(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
