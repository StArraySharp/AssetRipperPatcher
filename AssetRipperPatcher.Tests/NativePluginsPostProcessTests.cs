using AssetRipperPatcher;
using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

/// <summary>
/// 导出后处理（<see cref="NativePluginsPostProcess"/>）的回归测试：
/// 插件 <c>.meta</c> 的平台判定，以及「裸 DLL 换包」时**是否安全删除**的判断。
/// </summary>
/// <remarks>
/// 每个用例必须拿到独立的临时目录：NUnit 默认复用同一个 fixture 实例，
/// 会让上一个用例留下的插件文件污染下一个用例的计数。
/// </remarks>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class NativePluginsPostProcessTests : IDisposable
{
    private readonly string _root;

    public NativePluginsPostProcessTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "arp-plugins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "Assets"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结论
        }
    }

    private string PluginFile(string relativePath)
    {
        string full = Path.Combine(_root, "Assets", "Plugins", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (Path.GetFileName(full) == "Newtonsoft.Json.dll")
            File.Copy(typeof(Newtonsoft.Json.JsonConvert).Assembly.Location, full);
        else
            File.WriteAllBytes(full, [0x4D, 0x5A]);
        return full;
    }

    private string AssetsDir => Path.Combine(_root, "Assets");

    private static string Read(string path) => File.ReadAllText(path);

    private static HashSet<string> Referenced(params string[] names) =>
        new(names, StringComparer.OrdinalIgnoreCase);

    // ---------- .meta 生成 ----------

    [Test]
    public void Copies_plugin_files_into_new_nested_directories()
    {
        string source = Path.Combine(_root, "Source");
        string relative = Path.Combine("resources", "locales", "sample.pak");
        string sourceFile = Path.Combine(source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!);
        File.WriteAllText(sourceFile, "plugin resource");

        string target = Path.Combine(AssetsDir, "Plugins");
        NativePluginsPatch.CopyDirectory(source, target);

        Assert.That(Read(Path.Combine(target, relative)), Is.EqualTo("plugin resource"));
    }

    [Test]
    public void Writes_meta_for_native_library_and_platform_is_from_folder()
    {
        PluginFile(Path.Combine("x86_64", "foo.dll"));
        Dictionary<string, string> packages = new();

        (int metas, int removed, int kept) = NativePluginsPostProcess.Run(AssetsDir, packages);

        Assert.That(metas, Is.EqualTo(1));
        Assert.That(removed, Is.EqualTo(0));
        Assert.That(kept, Is.EqualTo(0));
        Assert.That(packages, Is.Empty);

        string meta = Read(Path.Combine(_root, "Assets", "Plugins", "x86_64", "foo.dll.meta"));
        TestContext.Out.WriteLine(meta);
        Assert.That(meta, Does.Contain("PluginImporter:"));
        Assert.That(meta, Does.Contain("Standalone: Win64"));
        Assert.That(meta, Does.Contain("CPU: x86_64"));
        // 「Any」必须先关掉，否则等于全平台可用。
        Assert.That(meta, Does.Contain(": Any"));
        Assert.That(meta, Does.Contain("enabled: 0"));
    }

    [Test]
    public void Android_folder_produces_android_platform_block()
    {
        PluginFile(Path.Combine("Android", "arm64-v8a", "libfoo.so"));
        NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());

        string meta = Read(Path.Combine(_root, "Assets", "Plugins", "Android", "arm64-v8a", "libfoo.so.meta"));
        TestContext.Out.WriteLine(meta);
        Assert.That(meta, Does.Contain("Android"));
    }

    [Test]
    public void Existing_native_meta_preserves_guid_and_enables_editor()
    {
        string dll = PluginFile(Path.Combine("x86_64", "bar.dll"));
        string metaPath = dll + ".meta";
        const string original = "fileFormatVersion: 2\nguid: 0123456789abcdef0123456789abcdef\n";
        File.WriteAllText(metaPath, original);

        (int metas, _, _) = NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());

        Assert.That(metas, Is.EqualTo(1));
        Assert.That(Read(metaPath), Does.Contain("0123456789abcdef0123456789abcdef"));
        Assert.That(Read(metaPath), Does.Contain("Exclude Editor: 0"));
        Assert.That(NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>()).MetasWritten, Is.Zero);
    }

    [TestCase("x86_64/native.dll", "Windows", "x86_64")]
    [TestCase("ARM64/native.dll", "Windows", "ARM64")]
    [TestCase("Linux64/libnative.so", "Linux", "x86_64")]
    [TestCase("Mac/libnative.dylib", "OSX", "AnyCPU")]
    public void New_desktop_plugins_enable_only_matching_editor(string path, string os, string cpu)
    {
        string plugin = PluginFile(path);
        NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());
        var yaml = new YamlDotNet.RepresentationModel.YamlStream();
        yaml.Load(new StringReader(Read(plugin + ".meta")));
        var platforms = yaml.Documents[0].RootNode["PluginImporter"]["platformData"];
        var editor = platforms[2]["second"];
        Assert.Multiple(() =>
        {
            Assert.That(platforms[0]["second"]["enabled"].ToString(), Is.EqualTo("0"));
            Assert.That(platforms[0]["second"]["settings"]["Exclude Editor"].ToString(), Is.EqualTo("0"));
            Assert.That(platforms[2]["first"]["Editor"].ToString(), Is.EqualTo("Editor"));
            Assert.That(editor["enabled"].ToString(), Is.EqualTo("1"));
            Assert.That(editor["settings"]["CPU"].ToString(), Is.EqualTo(cpu));
            Assert.That(editor["settings"]["OS"].ToString(), Is.EqualTo(os));
            if (os == "Windows")
                Assert.That(platforms[1]["second"]["settings"]["CPU"].ToString(), Is.EqualTo(cpu));
        });
        Assert.That(NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>()).MetasWritten, Is.Zero);
    }

    [TestCase("Android/arm64-v8a/libfoo.so")]
    [TestCase("iOS/libfoo.a")]
    public void Mobile_plugins_stay_out_of_editor(string path)
    {
        string plugin = PluginFile(path);
        NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());
        Assert.That(Read(plugin + ".meta"), Does.Contain("Exclude Editor: 1"));
    }

    private string UpdateExistingPlugin(string text, string folder = "x86_64")
    {
        string path = PluginFile(Path.Combine(folder, "foo.dll")) + ".meta";
        File.WriteAllText(path, text);
        NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());
        return Read(path);
    }

    [Test]
    public void Updates_unity_v2_empty_key_and_keeps_player_configuration()
    {
        const string text = """
            fileFormatVersion: 2
            guid: 0123456789abcdef0123456789abcdef
            PluginImporter:
              serializedVersion: 2
              platformData:
              - first:
                  : Any
                second:
                  enabled: 1
                  settings: {}
              - first:
                  Editor: Editor
                second:
                  enabled: 0
                  settings:
                    OS: AnyOS
              - first:
                  Standalone: Win64
                second:
                  enabled: 1
                  settings:
                    CPU: x86_64
            """;
        string updated = UpdateExistingPlugin(text);
        var yaml = new YamlDotNet.RepresentationModel.YamlStream();
        yaml.Load(new StringReader(updated));
        var platforms = yaml.Documents[0].RootNode["PluginImporter"]["platformData"];
        Assert.Multiple(() =>
        {
            Assert.That(platforms[0]["second"]["settings"]["Exclude Editor"].ToString(), Is.EqualTo("0"));
            Assert.That(platforms[1]["second"]["enabled"].ToString(), Is.EqualTo("1"));
            Assert.That(platforms[2]["second"]["enabled"].ToString(), Is.EqualTo("1"));
            Assert.That(platforms[2]["second"]["settings"]["CPU"].ToString(), Is.EqualTo("x86_64"));
            Assert.That(UpdateExistingPlugin(updated), Is.EqualTo(updated));
        });
    }

    [Test]
    public void Updates_v3_editor_block_and_keeps_player_configuration()
    {
        const string text = """
            fileFormatVersion: 2
            guid: 0123456789abcdef0123456789abcdef
            PluginImporter:
              serializedVersion: 3
              platformData:
                Any:
                  enabled: 1
                  settings:
                    Exclude Editor: 1
                    Exclude Win64: 0
                Editor:
                  enabled: 0
                  settings:
                    OS: AnyOS
                Win64:
                  enabled: 1
                  settings:
                    CPU: x86_64
            """;
        string updated = UpdateExistingPlugin(text);
        var yaml = new YamlDotNet.RepresentationModel.YamlStream();
        yaml.Load(new StringReader(updated));
        var platforms = yaml.Documents[0].RootNode["PluginImporter"]["platformData"];
        Assert.Multiple(() =>
        {
            Assert.That(platforms["Editor"]["enabled"].ToString(), Is.EqualTo("1"));
            Assert.That(platforms["Any"]["settings"]["Exclude Editor"].ToString(), Is.EqualTo("0"));
            Assert.That(platforms["Win64"]["enabled"].ToString(), Is.EqualTo("1"));
            Assert.That(platforms["Win64"]["settings"]["CPU"].ToString(), Is.EqualTo("x86_64"));
        });
    }

    [Test]
    public void Migrates_old_arm64_meta_without_changing_guid_or_enabling_any()
    {
        const string text = """
            fileFormatVersion: 2
            guid: 0123456789abcdef0123456789abcdef
            PluginImporter:
              serializedVersion: 3
              platformData:
                Any:
                  enabled: 0
                  settings: {Exclude Editor: 1}
                Win64:
                  enabled: 1
                  settings: {CPU: x86_64}
                Editor:
                  enabled: 0
                  settings: {}
            """;
        string updated = UpdateExistingPlugin(text, "ARM64");
        var yaml = new YamlDotNet.RepresentationModel.YamlStream();
        yaml.Load(new StringReader(updated));
        var platforms = yaml.Documents[0].RootNode["PluginImporter"]["platformData"];
        Assert.Multiple(() =>
        {
            Assert.That(updated, Does.Contain("guid: 0123456789abcdef0123456789abcdef"));
            Assert.That(platforms["Any"]["enabled"].ToString(), Is.EqualTo("0"));
            Assert.That(platforms["Editor"]["enabled"].ToString(), Is.EqualTo("1"));
            Assert.That(platforms["Editor"]["settings"]["OS"].ToString(), Is.EqualTo("Windows"));
            Assert.That(platforms["Editor"]["settings"]["CPU"].ToString(), Is.EqualTo("ARM64"));
            Assert.That(platforms["Win64"]["settings"]["CPU"].ToString(), Is.EqualTo("ARM64"));
            Assert.That(UpdateExistingPlugin(updated, "ARM64"), Is.EqualTo(updated));
        });
    }

    [Test]
    public void Managed_assembly_keeps_existing_editor_settings()
    {
        string plugin = PluginFile("Custom.Managed.dll");
        File.Copy(typeof(NativePluginsPostProcessTests).Assembly.Location, plugin, true);
        const string original = "fileFormatVersion: 2\nguid: 0123456789abcdef0123456789abcdef\n";
        File.WriteAllText(plugin + ".meta", original);
        NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());
        Assert.That(File.ReadAllText(plugin + ".meta"), Is.EqualTo(original));
    }

    /// <summary>同一路径重复跑必须得到同样的 GUID，否则每次导出都在版本控制里产生伪改动。</summary>
    [Test]
    public void Meta_guid_is_deterministic_across_runs()
    {
        PluginFile(Path.Combine("x86_64", "baz.dll"));
        NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());
        string first = Read(Path.Combine(_root, "Assets", "Plugins", "x86_64", "baz.dll.meta"));

        File.Delete(Path.Combine(_root, "Assets", "Plugins", "x86_64", "baz.dll.meta"));
        NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());
        string second = Read(Path.Combine(_root, "Assets", "Plugins", "x86_64", "baz.dll.meta"));

        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void Missing_plugins_directory_is_not_an_error()
    {
        (int metas, int removed, int kept) = NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>());
        Assert.That(metas, Is.EqualTo(0));
        Assert.That(removed, Is.EqualTo(0));
        Assert.That(kept, Is.EqualTo(0));
    }

    // ---------- 删 DLL 的安全性判断 ----------

    /// <summary>
    /// 核心用例：命中映射表但**没有脚本引用** → 安全删除。
    /// 纯类库（Newtonsoft.Json）就是这种情况。
    /// </summary>
    [Test]
    public void Unreferenced_packaged_dll_is_removed()
    {
        string dll = PluginFile(Path.Combine("x86_64", "Newtonsoft.Json.dll"));
        Dictionary<string, string> packages = new();

        (int metas, int removed, int kept) = NativePluginsPostProcess.Run(
            AssetsDir, packages, referencedAssemblies: Referenced());

        Assert.That(File.Exists(dll), Is.False, "无脚本引用的 DLL 应该被删除");
        Assert.That(removed, Is.EqualTo(1));
        Assert.That(kept, Is.EqualTo(0));
        Assert.That(metas, Is.EqualTo(0));
        Assert.That(packages.ContainsKey("com.unity.nuget.newtonsoft-json"), Is.True);
        Assert.That(packages["com.unity.nuget.newtonsoft-json"], Is.EqualTo("3.2.1"));
    }

    /// <summary>
    /// 核心用例：命中映射表但**有脚本引用** → 必须保留。
    /// 删掉它会让工程里所有指向它的 m_Script 变成 Missing (Mono Script)，
    /// 而包内程序集的 GUID 是 Unity 导入时随机生成的，导出阶段无法回填。
    /// </summary>
    [Test]
    public void Referenced_packaged_dll_is_kept()
    {
        string dll = PluginFile(Path.Combine("x86_64", "Newtonsoft.Json.dll"));
        Dictionary<string, string> packages = new();

        (int metas, int removed, int kept) = NativePluginsPostProcess.Run(
            AssetsDir, packages, referencedAssemblies: Referenced("Newtonsoft.Json"));

        Assert.That(File.Exists(dll), Is.True, "有脚本引用的 DLL 必须保留");
        Assert.That(removed, Is.EqualTo(0));
        Assert.That(kept, Is.EqualTo(1));
        // 包依赖仍然要登记：包能提供 Editor 程序集与资源。
        Assert.That(packages.ContainsKey("com.unity.nuget.newtonsoft-json"), Is.True);
        // 保留的 DLL 也要补 .meta，否则默认全平台可用。
        Assert.That(metas, Is.EqualTo(1));
        Assert.That(File.Exists(dll + ".meta"), Is.True);
    }

    /// <summary>
    /// 调用方没提供引用信息（null）时必须保守：一律不删。
    /// </summary>
    [Test]
    public void Missing_reference_info_keeps_the_dll()
    {
        string dll = PluginFile("Newtonsoft.Json.dll");

        (_, int removed, int kept) = NativePluginsPostProcess.Run(
            AssetsDir, new Dictionary<string, string>(), referencedAssemblies: null);

        Assert.That(File.Exists(dll), Is.True);
        Assert.That(removed, Is.EqualTo(0));
        Assert.That(kept, Is.EqualTo(1));
    }

    /// <summary>强制删除：即使有脚本引用也删（用户显式要求）。</summary>
    [Test]
    public void Force_flag_removes_even_when_referenced()
    {
        string dll = PluginFile("Newtonsoft.Json.dll");

        (_, int removed, int kept) = NativePluginsPostProcess.Run(
            AssetsDir, new Dictionary<string, string>(),
            referencedAssemblies: Referenced("Newtonsoft.Json"),
            removePackagedDlls: true);

        Assert.That(File.Exists(dll), Is.False);
        Assert.That(removed, Is.EqualTo(1));
        Assert.That(kept, Is.EqualTo(0));
    }

    [Test]
    public void Removal_uses_managed_identity_across_assets_and_removes_sidecars()
    {
        string folder = Directory.CreateDirectory(Path.Combine(AssetsDir, "ThirdParty")).FullName;
        string dll = Path.Combine(folder, "RenamedPackage.dll");
        File.Copy(typeof(Newtonsoft.Json.JsonConvert).Assembly.Location, dll);
        const string guid = "1234567890abcdef1234567890abcdef";
        File.WriteAllText(dll + ".meta", $"fileFormatVersion: 2\nguid: {guid}\n");
        foreach (string file in new[] { Path.ChangeExtension(dll, ".pdb"), Path.ChangeExtension(dll, ".xml"), dll + ".mdb" })
        {
            File.WriteAllText(file, "data");
            File.WriteAllText(file + ".meta", "meta");
        }
        var guids = new Dictionary<string, string>();
        var packages = new Dictionary<string, string>();
        NativePluginsPostProcess.Run(AssetsDir, packages);
        Assert.That(File.Exists(dll), Is.True);
        var result = NativePluginsPostProcess.Run(AssetsDir, packages, Referenced("Newtonsoft.Json"), true, guids);
        Assert.That(result.DllsRemoved, Is.EqualTo(1));
        Assert.That(guids[guid], Is.EqualTo("Newtonsoft.Json"));
        Assert.That(packages.ContainsKey("com.unity.nuget.newtonsoft-json"), Is.True);
        Assert.That(Directory.EnumerateFiles(folder), Is.Empty);
    }

    [Test]
    public void Forced_cleanup_preserves_native_and_unrelated_assemblies_even_with_package_filenames()
    {
        string native = PluginFile("Unity.Burst.dll");
        string unrelated = Path.Join(AssetsDir, "Unity.TextMeshPro.dll");
        File.Copy(typeof(NativePluginsPostProcessTests).Assembly.Location, unrelated);
        var result = NativePluginsPostProcess.Run(AssetsDir, new Dictionary<string, string>(), removePackagedDlls: true);
        Assert.That(result.DllsRemoved, Is.Zero);
        Assert.That(File.Exists(native), Is.True);
        Assert.That(File.Exists(native + ".meta"), Is.True);
        Assert.That(File.Exists(unrelated), Is.True);
        Assert.That(File.Exists(unrelated + ".meta"), Is.False);
    }

    [TestCase("Unity.Services.Core.Threading", "com.unity.services.core")]
    [TestCase("Unity.Burst.Unsafe", "com.unity.burst")]
    [TestCase("Unity.Mathematics", "com.unity.mathematics")]
    [TestCase("Unity.InternalAPIEngineBridge.004", "com.unity.ugui")]
    [TestCase("UnityEngine.VectorGraphicsModule", "com.unity.modules.vectorgraphics")]
    [TestCase("UnityFileDialog", null)]
    [TestCase("UniTask.TextMeshPro", null)]
    [TestCase("Unity.Services.Core.Custom", null)]
    public void Runtime_package_lookup_is_exact_and_opt_in(string name, string? expected)
    {
        var packages = new Dictionary<string, string>();
        Assert.That(NativePluginsPostProcess.ResolvePackage(name, packages, true)?.Name, Is.EqualTo(expected));
        Assert.That(NativePluginsPostProcess.ResolvePackage(name, packages, false), Is.Null);
    }

    [Test]
    public void Script_repair_uses_the_exported_dll_guid()
    {
        const string guid = "10101010101010101010101010101010";
        const string assembly = "Unity.TextMeshPro";
        var entry = UnityPackageCatalog.ForAssembly(assembly).First(t => t.TypeName == "TMP_FontAsset");
        long id = UnityPackageCatalog.CalculateScriptFileId(entry.Namespace, entry.TypeName);
        string asset = Path.Join(AssetsDir, "Font.asset");
        File.WriteAllText(asset, $"  m_Script: {{fileID: {id}, guid: {guid}, type: 3}}\n");
        var result = ScriptReferenceRewriter.Run(AssetsDir, Referenced(assembly),
            new Dictionary<string, string> { [guid] = assembly });
        Assert.That(result.ReferencesRewritten, Is.EqualTo(1));
        Assert.That(File.ReadAllText(asset), Does.Contain($"fileID: 11500000, guid: {entry.Guid}"));
    }

    [TestCase("--remove-packaged-dlls", true)]
    [TestCase("--no-remove-packaged-dlls", false)]
    public void Explicit_cleanup_option_overrides_saved_settings(string option, bool enabled)
    {
        var before = (AppState.RemovePackagedDlls, AppState.RemovePackagedDllsFromCommandLine);
        try
        {
            AppState.RemovePackagedDlls = !enabled;
            AppState.RemovePackagedDllsFromCommandLine = false;
            Assert.That(CommandLineOptions.Apply(["game", option, "export"]), Is.EqualTo(new[] { "game", "export" }));
            Assert.That(AppState.RemovePackagedDlls, Is.EqualTo(enabled));
            Assert.That(AppState.RemovePackagedDllsFromCommandLine, Is.True);
        }
        finally
        {
            (AppState.RemovePackagedDlls, AppState.RemovePackagedDllsFromCommandLine) = before;
        }
    }

    /// <summary>删 DLL 时同名的 .pdb / .xml 也要清掉，否则留下孤儿文件。</summary>
    [Test]
    public void Removed_dll_takes_its_pdb_and_xml_with_it()
    {
        string dll = PluginFile("Newtonsoft.Json.dll");
        File.WriteAllText(Path.ChangeExtension(dll, ".pdb"), "x");
        File.WriteAllText(Path.ChangeExtension(dll, ".xml"), "x");

        NativePluginsPostProcess.Run(
            AssetsDir, new Dictionary<string, string>(), referencedAssemblies: Referenced());

        Assert.That(File.Exists(Path.ChangeExtension(dll, ".pdb")), Is.False);
        Assert.That(File.Exists(Path.ChangeExtension(dll, ".xml")), Is.False);
    }

    /// <summary>不在映射表里的 DLL 永远不该被删——那可能是游戏自己的程序集。</summary>
    [Test]
    public void Unmapped_dll_is_never_removed()
    {
        string dll = PluginFile(Path.Combine("x86_64", "MyGame.Custom.dll"));

        (_, int removed, int kept) = NativePluginsPostProcess.Run(
            AssetsDir, new Dictionary<string, string>(), referencedAssemblies: Referenced());

        Assert.That(File.Exists(dll), Is.True);
        Assert.That(removed, Is.EqualTo(0));
        Assert.That(kept, Is.EqualTo(0));
    }
}
