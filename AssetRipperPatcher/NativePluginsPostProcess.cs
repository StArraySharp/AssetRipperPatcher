using System.Text;
using System.Text.RegularExpressions;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using YamlDotNet.RepresentationModel;
using AssetRipper.Import.Structure.Assembly;
using AssetRipper.Processing;
using AssetRipper.SourceGenerated.Classes.ClassID_115;

namespace AssetRipperPatcher;

/// <summary>
/// 导出后处理：给 <c>Assets/Plugins/</c> 下的原生库补 <c>.meta</c>（PluginImporter），
/// 并把「其实是 UPM 包产物」的 DLL 换成清单里的包依赖。
///
/// <para><b>为什么需要。</b>
/// 直接把 <c>Game_Data/Plugins/</c> 拷进 <c>Assets/Plugins/</c> 有两个后果：</para>
/// <list type="number">
/// <item>没有 <c>.meta</c>，Unity 会用 PluginImporter 默认值——<b>全平台全架构都勾上</b>。
/// 一个 Windows x86_64 的 <c>.dll</c> 因此被当成「任何平台可用」，
/// Android/iOS 构建时就会链接错架构甚至直接失败。</item>
/// <item>裸 DLL 抢占了本该由包提供的程序集，一旦装上同名包就报 CS0433。</item>
/// </list>
/// </summary>
internal static partial class NativePluginsPostProcess
{
    /// <summary>按源目录名推断 Unity 平台设置。键忽略大小写。</summary>
    private static readonly Dictionary<string, PlatformRule> PlatformByFolder =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Standalone
            ["x86"] = new("Standalone", "Win", "x86"),
            ["x86_64"] = new("Standalone", "Win64", "x86_64"),
            ["ARM64"] = new("Standalone", "Win64", "ARM64"),
            ["x64"] = new("Standalone", "Win64", "x86_64"),
            ["Win"] = new("Standalone", "Win", "AnyCPU"),
            ["Win64"] = new("Standalone", "Win64", "AnyCPU"),
            ["Mac"] = new("Standalone", "OSXUniversal", "AnyCPU"),
            ["MacOS"] = new("Standalone", "OSXUniversal", "AnyCPU"),
            ["Linux"] = new("Standalone", "Linux64", "x86_64"),
            ["Linux64"] = new("Standalone", "Linux64", "x86_64"),
            // Mobile
            ["Android"] = new("Android", "", "AnyCPU"),
            ["iOS"] = new("iPhone", "", "AnyCPU"),
            // 编辑器专用
            ["Editor"] = new("Editor", "Editor", "AnyCPU"),
        };

    private readonly record struct PlatformRule(string Platform, string PlatformSub, string Cpu);

    /// <summary>Unity 认为「这是一个插件」的扩展名。</summary>
    private static readonly HashSet<string> PluginExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".dll", ".so", ".bundle", ".dylib", ".a", ".aar", ".jar" };

    /// <summary>
    /// 对 <paramref name="assetsDirectory"/> 下的 Plugins 目录做后处理。
    /// </summary>
    /// <param name="assetsDirectory"><c>ExportedProject/Assets</c>。</param>
    /// <param name="packages">收集到的「需要的包」，由调用方写进 manifest。</param>
    /// <param name="referencedAssemblies">
    /// 被工程真实引用的程序集名（由 <see cref="CollectReferencedAssemblies"/> 得到）。
    ///
    /// <para><b>这是删 DLL 的安全前提。</b>
    /// 命中映射表只说明「这个 DLL 是包的产物」，不代表「删掉它安全」。
    /// 只有当该程序集**没有被任何脚本引用**时才删——纯类库（Newtonsoft.Json、
    /// UniTask、DOTween 运行时）删了无事，带自定义 <c>MonoBehaviour</c> 的删了就是满屏
    /// <c>Missing (Mono Script)</c>。</para>
    ///
    /// <para>为 null 表示调用方没提供信息，此时一律**不删**（保守）。</para>
    /// </param>
    /// <param name="removePackagedDlls">
    /// 强制删除命中映射表的 DLL，**即使它被脚本引用**。
    /// 只在你确认工程不依赖那些脚本时才用。
    /// </param>
    /// <param name="removedAssemblyGuids">记录已移除程序集在导出工程中的 GUID，供脚本引用修复使用。</param>
    /// <returns>补的 .meta 数量、删掉的 DLL 数量、因被引用而保留的 DLL 数量。</returns>
    public static (int MetasWritten, int DllsRemoved, int DllsKept) Run(
        string assetsDirectory,
        IDictionary<string, string> packages,
        ISet<string>? referencedAssemblies = null,
        bool removePackagedDlls = false,
        IDictionary<string, string>? removedAssemblyGuids = null)
    {
        string pluginsRoot = Path.Combine(assetsDirectory, "Plugins");
        string searchRoot = removePackagedDlls ? assetsDirectory : pluginsRoot;
        if (!Directory.Exists(searchRoot))
        {
            return (0, 0, 0);
        }

        int metas = 0;
        int removed = 0;
        int kept = 0;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        string pluginPrefix = pluginsRoot + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(searchRoot, "*", options))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            bool inPlugins = file.StartsWith(pluginPrefix, StringComparison.OrdinalIgnoreCase);
            if (!PluginExtensions.Contains(ext) || (!inPlugins && ext != ".dll")) continue;

            var dll = ext == ".dll" ? InspectDll(file) : default;
            if (dll.Assembly is { } assembly && ResolvePackage(assembly, packages, removePackagedDlls) is { } package)
            {
                if (!packages.ContainsKey(package.Name))
                    packages[package.Name] = package.Version;

                bool referenced = referencedAssemblies is null || referencedAssemblies.Contains(assembly);
                if (referenced && !removePackagedDlls)
                {
                    Console.WriteLine($"[Plugins] 保留 '{Path.GetFileName(file)}'（包 {package.Name}），仍有脚本引用");
                    kept++;
                }
                else
                {
                    // Capture the actual exported GUID before deleting its sidecar. It can
                    // differ from the standard assembly hash when a GUID seed is used.
                    if (removedAssemblyGuids is not null)
                        removedAssemblyGuids[UnityPackageCatalog.CalculateAssemblyGuid(assembly).ToString()] = assembly;
                    if (removedAssemblyGuids is not null && File.Exists(file + ".meta"))
                    {
                        var metaGuid = Regex.Match(File.ReadAllText(file + ".meta"), @"(?m)^guid: ([0-9a-fA-F]{32})\s*$");
                        if (metaGuid.Success) removedAssemblyGuids[metaGuid.Groups[1].Value] = assembly;
                    }
                    Console.WriteLine($"[Plugins] 删除 '{Path.GetFileName(file)}' -> {package.Name}");
                    File.Delete(file);
                    File.Delete(file + ".meta");
                    foreach (string sibling in new[] { Path.ChangeExtension(file, ".pdb"), Path.ChangeExtension(file, ".xml"), file + ".mdb" })
                    {
                        File.Delete(sibling);
                        File.Delete(sibling + ".meta");
                    }
                    removed++;
                    continue;
                }
            }

            // The broad search is only for managed package assemblies.
            if (!inPlugins) continue;
            bool native = ext == ".dll" ? !dll.Managed : ext is ".so" or ".dylib" or ".bundle" or ".a";
            PlatformRule rule = ResolvePlatform(pluginsRoot, file);
            if (native && rule.Platform == "Standalone")
            {
                rule = ext switch
                {
                    ".dll" when dll.Cpu is { } cpu => new("Standalone", cpu == "x86" ? "Win" : "Win64", cpu),
                    ".so" => new("Standalone", "Linux64", rule.Cpu),
                    ".dylib" or ".bundle" => new("Standalone", "OSXUniversal",
                        rule.PlatformSub == "OSXUniversal" ? rule.Cpu : "AnyCPU"),
                    _ => rule,
                };
            }
            string metaPath = file + ".meta";
            if (File.Exists(metaPath))
            {
                if (native)
                {
                    string original = File.ReadAllText(metaPath);
                    string updated = ConfigureNativeImporter(original, rule, ext);
                    if (updated != original)
                    {
                        File.WriteAllText(metaPath, updated, new UTF8Encoding(false));
                        metas++;
                    }
                }
                continue;
            }
            string guid = AppState.DeterministicGuid
                ? Patches.DeterministicGuidPatch.Derive(AppState.GuidSeed, "plugin",
                    Path.GetRelativePath(pluginsRoot, file).Replace(Path.DirectorySeparatorChar, '/')).ToString()
                : DeterministicGuid(file);
            string meta = BuildPluginMeta(guid, rule);
            File.WriteAllText(metaPath, native ? ConfigureNativeImporter(meta, rule, ext) : meta, new UTF8Encoding(false));
            metas++;
        }

        // 收尾：剔除「被清单里其它包内置」的条目。
        // 典型场景是 UGUI 2.0+ 已自带 TextMeshPro，再写 com.unity.textmeshpro
        // 会让两个包各带一份 Unity.TextMeshPro.dll → CS0433。
        foreach (string name in UnityPackageCatalog.RemoveSuperseded(packages))
        {
            Console.WriteLine($"[Plugins] {name} 已被清单里的其它包内置，跳过");
        }

        return (metas, removed, kept);
    }

    internal static (string Name, string Version)? ResolvePackage(string assembly,
        IDictionary<string, string> packages, bool includeRuntimePackages)
    {
        if (UnityPackageCatalog.TryResolvePackage(assembly, out UnityPackage? first))
        {
            UnityPackage package = UnityPackageCatalog.ChooseProvider(assembly,
                new HashSet<string>(packages.Keys, StringComparer.OrdinalIgnoreCase), default) ?? first;
            return (package.name, UnityPackageCatalog.GetManifestVersion(package.version));
        }
        if (!includeRuntimePackages) return null;

        // The script catalog omits some runtime-only packages, precompiled DLLs
        // and built-in modules. Match exact assembly identities, never a Unity* glob.
        return assembly switch
        {
            "Unity.Burst" or "Unity.Burst.Unsafe" => ("com.unity.burst", "1.8.29"),
            "Unity.Mathematics" => ("com.unity.mathematics", "1.3.2"),
            "Unity.InternalAPIEngineBridge.004" => ("com.unity.ugui", "2.0.0"),
            "Unity.Services.Core" or "Unity.Services.Core.Analytics" or "Unity.Services.Core.Components"
                or "Unity.Services.Core.Configuration" or "Unity.Services.Core.Device"
                or "Unity.Services.Core.Environments" or "Unity.Services.Core.Environments.Internal"
                or "Unity.Services.Core.Internal" or "Unity.Services.Core.Networking"
                or "Unity.Services.Core.Registration" or "Unity.Services.Core.Scheduler"
                or "Unity.Services.Core.Telemetry" or "Unity.Services.Core.Threading"
                => ("com.unity.services.core", "1.18.0"),
            "UnityEngine.AdaptivePerformanceModule" => ("com.unity.modules.adaptiveperformance", "1.0.0"),
            "UnityEngine.HierarchyModule" => ("com.unity.modules.hierarchy", "1.0.0"),
            "UnityEngine.HierarchyCoreModule" => ("com.unity.modules.hierarchycore", "1.0.0"),
            "UnityEngine.PhysicsBackendPhysXModule" => ("com.unity.modules.physics", "1.0.0"),
            "UnityEngine.VectorGraphicsModule" => ("com.unity.modules.vectorgraphics", "1.0.0"),
            _ => null,
        };
    }

    private static (bool Managed, string? Cpu, string? Assembly) InspectDll(string file)
    {
        try
        {
            using FileStream stream = File.OpenRead(file);
            using PEReader reader = new(stream);
            if (reader.HasMetadata)
            {
                MetadataReader metadata = reader.GetMetadataReader();
                return (true, null, metadata.IsAssembly ? metadata.GetString(metadata.GetAssemblyDefinition().Name) : null);
            }
            return (false, reader.PEHeaders.CoffHeader.Machine switch
            {
                Machine.Amd64 => "x86_64",
                Machine.Arm64 => "ARM64",
                Machine.I386 => "x86",
                _ => null,
            }, null);
        }
        catch (BadImageFormatException)
        {
            return default;
        }
    }

    // Unity serializes platformData as pairs in v2 and as a mapping in v3.
    private static string ConfigureNativeImporter(string text, PlatformRule rule, string extension)
    {
        var yaml = new YamlStream();
        // Unity writes the Any platform with an implicit empty key. YamlDotNet's
        // representation model requires that empty key to be quoted.
        string normalized = Regex.Replace(text, @"(?m)^(\s*):(?=\s)", "$1'':");
        yaml.Load(new StringReader(normalized));
        var root = (YamlMappingNode)yaml.Documents.Single().RootNode;
        if (!root.Children.TryGetValue("PluginImporter", out var node))
        {
            node = new YamlMappingNode { { "serializedVersion", "2" } };
            root.Add("PluginImporter", node);
        }
        var importer = (YamlMappingNode)node;
        if (!importer.Children.TryGetValue("platformData", out var platforms))
        {
            platforms = importer.Children.TryGetValue("serializedVersion", out var version) && version.ToString() == "3"
                ? new YamlMappingNode() : new YamlSequenceNode();
            importer.Add("platformData", platforms);
        }
        YamlMappingNode any;
        YamlMappingNode editor;
        if (platforms is YamlMappingNode mapping)
        {
            any = GetMap(mapping, "Any");
            editor = GetMap(mapping, "Editor");
        }
        else
        {
            var sequence = (YamlSequenceNode)platforms;
            any = GetPlatform(sequence, "", "Any");
            editor = GetPlatform(sequence, "Editor", "Editor");
        }
        string? editorOS = rule.Platform is "Android" or "iPhone" ? null : extension switch
        {
            ".dll" => "Windows",
            ".so" => "Linux",
            ".dylib" or ".bundle" => "OSX",
            _ => null,
        };
        bool enabled = editorOS != null;
        GetMap(any, "settings").Children["Exclude Editor"] = new YamlScalarNode(enabled ? "0" : "1");
        if (!any.Children.ContainsKey("enabled")) any.Children["enabled"] = new YamlScalarNode("0");
        editor.Children["enabled"] = new YamlScalarNode(enabled ? "1" : "0");
        var settings = GetMap(editor, "settings");
        if (enabled)
        {
            settings.Children["OS"] = new YamlScalarNode(editorOS);
            settings.Children["CPU"] = new YamlScalarNode(rule.Cpu);
            settings.Children["DefaultValueInitialized"] = new YamlScalarNode("true");
        }

        // Older exports labelled ARM64 DLLs as x86_64, colliding with their x64 siblings.
        if (extension == ".dll" && rule.PlatformSub == "Win64" && rule.Cpu == "ARM64")
        {
            var win64 = platforms is YamlMappingNode map
                ? GetMap(map, "Win64")
                : GetPlatform((YamlSequenceNode)platforms, "Standalone", "Win64");
            if (!win64.Children.ContainsKey("enabled")) win64.Children["enabled"] = new YamlScalarNode("1");
            GetMap(win64, "settings").Children["CPU"] = new YamlScalarNode(rule.Cpu);
        }
        using StringWriter output = new();
        yaml.Save(output, assignAnchors: false);
        return output.ToString();

        static YamlMappingNode GetMap(YamlMappingNode parent, string key)
        {
            if (parent.Children.TryGetValue(key, out var value) && value is YamlMappingNode map)
                return map;
            var created = new YamlMappingNode();
            parent.Children[key] = created;
            return created;
        }

        static YamlMappingNode GetPlatform(YamlSequenceNode sequence, string key, string value)
        {
            foreach (YamlMappingNode entry in sequence)
            {
                var first = GetMap(entry, "first");
                if (first.Children.TryGetValue(key, out var name) && ((YamlScalarNode)name).Value == value)
                    return GetMap(entry, "second");
            }
            var second = new YamlMappingNode();
            sequence.Add(new YamlMappingNode
            {
                { "first", new YamlMappingNode { { key, value } } },
                { "second", second },
            });
            return second;
        }
    }

    /// <summary>
    /// 判断某个程序集里是否有脚本**真的被工程引用**。
    ///
    /// <para><b>为什么这是删 DLL 的正确前提。</b>
    /// AssetRipper 给裸 DLL 里的脚本写引用
    /// <c>{fileID: MD4('s'+0+0+0+ns+name)[0..4], guid: MD5(assemblyName)}</c>。
    /// 删掉 DLL 后这些引用就悬空了——但**只有真的存在这种引用时才会悬空**。</para>
    ///
    /// <para>纯类库（Newtonsoft.Json、UniTask、DOTween 的运行时部分）里的类型
    /// 不是 <c>MonoBehaviour</c>，不会被场景/prefab 以 <c>m_Script</c> 引用，
    /// 删掉完全安全。反过来，带自定义 <c>MonoBehaviour</c> 的程序集删掉就会满屏
    /// <c>Missing (Mono Script)</c>。</para>
    ///
    /// <para>判断依据是 <see cref="IMonoScript"/> 是否存在：AssetRipper 只为
    /// 「被引用到的脚本」创建 <c>MonoScript</c> 资产（见 <c>ScriptExporter</c> 的
    /// <c>TryCreateCollection</c>），所以资产集合里有没有某个程序集的
    /// <c>IMonoScript</c>，就是「有没有脚本引用它」的权威答案。</para>
    /// </summary>
    /// <param name="gameData">已加载的游戏数据。</param>
    /// <returns>被引用的程序集名集合（不含扩展名，忽略大小写）。</returns>
    public static HashSet<string> CollectReferencedAssemblies(GameData gameData)
    {
        HashSet<string> referenced = new(StringComparer.OrdinalIgnoreCase);
        foreach (IMonoScript script in gameData.GameBundle.FetchAssets().OfType<IMonoScript>())
        {
            string assembly = script.GetAssemblyNameFixed();
            if (!string.IsNullOrEmpty(assembly))
            {
                referenced.Add(assembly);
            }
        }
        return referenced;
    }

    /// <summary>
    /// 由「文件相对 Plugins 的目录」推断平台规则。
    /// <c>Plugins/x86_64/foo.dll</c> → Standalone/Win64/x86_64；
    /// <c>Plugins/Android/</c> 或 <c>Plugins/Android/libs/arm64-v8a/</c> → Android。
    /// 直接放在 <c>Plugins/</c> 根下的按 Any 处理（与 Unity 默认一致，但只勾当前平台）。
    /// </summary>
    private static PlatformRule ResolvePlatform(string pluginsRoot, string file)
    {
        string relative = Path.GetRelativePath(pluginsRoot, file);
        string[] parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (PlatformByFolder.TryGetValue(parts[i], out PlatformRule rule))
            {
                return rule;
            }
        }
        // 兜底：按当前操作系统对应的 Standalone 目标。比「全平台」安全得多。
        return OperatingSystem.IsWindows()
            ? new PlatformRule("Standalone", "Win64", "x86_64")
            : OperatingSystem.IsMacOS()
                ? new PlatformRule("Standalone", "OSXUniversal", "AnyCPU")
                : new PlatformRule("Standalone", "Linux64", "x86_64");
    }

    /// <summary>
    /// 生成 PluginImporter 的 .meta。
    /// 结构照 Unity 自己写的（<c>fileFormatVersion: 2</c> + <c>PluginImporter</c> 段），
    /// GUID 由文件相对路径确定性生成，保证重复导出得到同一份工程。
    /// </summary>
    private static string BuildPluginMeta(string guid, PlatformRule rule)
    {
        StringBuilder sb = new();
        sb.AppendLine("fileFormatVersion: 2");
        sb.AppendLine($"guid: {guid}");
        sb.AppendLine("PluginImporter:");
        sb.AppendLine("  externalObjects: {}");
        sb.AppendLine("  serializedVersion: 2");
        sb.AppendLine("  iconMap: {}");
        sb.AppendLine("  executionOrder: {}");
        sb.AppendLine("  defineConstraints: []");
        sb.AppendLine("  isPreloaded: 0");
        sb.AppendLine("  isOverridable: 0");
        sb.AppendLine("  isExplicitlyReferenced: 0");
        sb.AppendLine("  validateReferences: 1");
        sb.AppendLine("  platformData:");
        // 先关掉「Any」，再打开具体平台——Unity 的 .meta 就是这个顺序。
        sb.AppendLine("  - first:");
        sb.AppendLine("      '': Any");
        sb.AppendLine("    second:");
        sb.AppendLine("      enabled: 0");
        sb.AppendLine("      settings: {}");
        if (rule.PlatformSub.Length > 0)
        {
            // 形如 `- first: {Standalone: Win64}`：一个键值对，不是两行。
            sb.AppendLine("  - first:");
            sb.AppendLine($"      {rule.Platform}: {rule.PlatformSub}");
            sb.AppendLine("    second:");
            sb.AppendLine("      enabled: 1");
            sb.AppendLine("      settings:");
            if (rule.Cpu.Length > 0 && !rule.Cpu.Equals("AnyCPU", StringComparison.Ordinal))
            {
                sb.AppendLine($"        CPU: {rule.Cpu}");
            }
        }
        else
        {
            sb.AppendLine("  - first:");
            sb.AppendLine($"      {rule.Platform}: ");
            sb.AppendLine("    second:");
            sb.AppendLine("      enabled: 1");
            sb.AppendLine("      settings: {}");
        }
        sb.AppendLine("  userData:");
        sb.AppendLine("  assetBundleName:");
        sb.AppendLine("  assetBundleVariant:");
        return sb.ToString();
    }

    /// <summary>
    /// 由路径确定性生成 GUID（Unity GUID 是 32 位小写十六进制）。
    /// 用 MD5 而不是 <see cref="Guid.NewGuid"/>：同一路径重复导出必须得到同一份工程，
    /// 否则每次导出都会在版本控制里产生大量「meta 变了」的伪改动。
    /// </summary>
    private static string DeterministicGuid(string path)
    {
        byte[] hash = System.Security.Cryptography.MD5.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
