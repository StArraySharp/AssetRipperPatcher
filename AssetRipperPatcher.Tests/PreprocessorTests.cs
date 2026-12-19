using System.Collections.Immutable;
using AssetRipper.IO.Files;
using AssetRipperPatcher.Preprocessing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

/// <summary>
/// 预处理插件系统：探测/解密的调用约定、插件排序与容错，以及真实 DLL 的加载。
/// </summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class PreprocessorTests : IDisposable
{
    private static readonly byte[] Magic = "ENC1"u8.ToArray();

    private readonly string _root;
    private readonly bool _originalEnabled;

    public PreprocessorTests()
    {
        _root = Path.Join(Path.GetTempPath(), "arp-preprocess-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _originalEnabled = AppState.PreprocessorsEnabled;
        AppState.PreprocessorsEnabled = true;
    }

    public void Dispose()
    {
        AppState.PreprocessorsEnabled = _originalEnabled;
        AssetPreprocessorRegistry.ResetForTests();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结论
        }
    }

    [Test]
    public void Plugin_can_probe_header_and_decrypt_full_file()
    {
        StripMagicPreprocessor plugin = new();
        AssetPreprocessorRegistry.ReplaceForTests([plugin]);

        string path = WriteFile("resources.assets", Magic.Concat("payload"u8.ToArray()).ToArray());

        Assert.That(AssetPreprocessorRegistry.CouldPreprocess(path, LocalFileSystem.Instance), Is.True);
        Assert.That(AssetPreprocessorRegistry.TryPreprocess(path, LocalFileSystem.Instance, out byte[] data), Is.True);
        Assert.That(data, Is.EqualTo("payload"u8.ToArray()));
        Assert.That(plugin.ProbeCount, Is.GreaterThan(0));
        Assert.That(plugin.ProcessCount, Is.EqualTo(1));
        Assert.That(AssetPreprocessorRegistry.ProcessedFileCount, Is.EqualTo(1));
    }

    [Test]
    public void Unclaimed_file_is_left_untouched()
    {
        StripMagicPreprocessor plugin = new();
        AssetPreprocessorRegistry.ReplaceForTests([plugin]);

        string path = WriteFile("plain.bin", "not encrypted"u8.ToArray());

        Assert.That(AssetPreprocessorRegistry.CouldPreprocess(path, LocalFileSystem.Instance), Is.False);
        Assert.That(AssetPreprocessorRegistry.TryPreprocess(path, LocalFileSystem.Instance, out byte[] data), Is.False);
        Assert.That(data, Is.Empty);
        Assert.That(plugin.ProcessCount, Is.Zero);
    }

    [Test]
    public void Disabled_switch_skips_all_plugins()
    {
        StripMagicPreprocessor plugin = new();
        AssetPreprocessorRegistry.ReplaceForTests([plugin]);
        string path = WriteFile("resources.assets", Magic.Concat("payload"u8.ToArray()).ToArray());

        AppState.PreprocessorsEnabled = false;

        Assert.That(AssetPreprocessorRegistry.CouldPreprocess(path, LocalFileSystem.Instance), Is.False);
        Assert.That(AssetPreprocessorRegistry.TryPreprocess(path, LocalFileSystem.Instance, out _), Is.False);
        Assert.That(plugin.ProbeCount, Is.Zero);
    }

    [Test]
    public void Higher_priority_plugin_runs_first_and_null_falls_through()
    {
        NullPreprocessor high = new(priority: 100);
        StripMagicPreprocessor low = new(priority: 0);
        AssetPreprocessorRegistry.ReplaceForTests([low, high]);

        string path = WriteFile("resources.assets", Magic.Concat("payload"u8.ToArray()).ToArray());

        Assert.That(AssetPreprocessorRegistry.TryPreprocess(path, LocalFileSystem.Instance, out byte[] data), Is.True);
        Assert.That(data, Is.EqualTo("payload"u8.ToArray()));
        Assert.That(high.ProcessCount, Is.EqualTo(1));
        Assert.That(low.ProcessCount, Is.EqualTo(1));
    }

    [Test]
    public void Throwing_plugin_is_isolated_and_next_plugin_still_runs()
    {
        AssetPreprocessorRegistry.ReplaceForTests([new ThrowingPreprocessor(priority: 100), new StripMagicPreprocessor()]);
        string path = WriteFile("resources.assets", Magic.Concat("payload"u8.ToArray()).ToArray());

        Assert.That(AssetPreprocessorRegistry.TryPreprocess(path, LocalFileSystem.Instance, out byte[] data), Is.True);
        Assert.That(data, Is.EqualTo("payload"u8.ToArray()));
    }

    [Test]
    public void Split_files_are_probed_and_read_as_one_logical_file()
    {
        StripMagicPreprocessor plugin = new();
        AssetPreprocessorRegistry.ReplaceForTests([plugin]);

        string path = Path.Join(_root, "resources.assets.split0");
        File.WriteAllBytes(path, Magic.Take(2).ToArray());
        File.WriteAllBytes(Path.Join(_root, "resources.assets.split1"), Magic.Skip(2).Concat("payload"u8.ToArray()).ToArray());

        Assert.That(AssetPreprocessorRegistry.TryPreprocess(path, LocalFileSystem.Instance, out byte[] data), Is.True);
        Assert.That(data, Is.EqualTo("payload"u8.ToArray()));
    }

    [Test]
    public void Context_restriction_blocks_unrelated_games()
    {
        RestrictedPreprocessor plugin = new();
        AssetPreprocessorRegistry.ReplaceForTests([plugin]);
        string path = WriteFile("resources.assets", Magic.Concat("payload"u8.ToArray()).ToArray());

        AssetPreprocessorRegistry.SetGameContext(new PreprocessorGameContext
        {
            ProductName = "SomeOtherGame",
            CompanyName = "SomeOtherCompany",
            UnityVersion = "2022.3.1",
        });
        Assert.That(AssetPreprocessorRegistry.CouldPreprocess(path, LocalFileSystem.Instance), Is.False);

        AssetPreprocessorRegistry.SetGameContext(new PreprocessorGameContext
        {
            ProductName = "TargetGame",
            CompanyName = "TargetCompany",
            UnityVersion = "2021.3.15",
        });
        Assert.That(AssetPreprocessorRegistry.CouldPreprocess(path, LocalFileSystem.Instance), Is.True);
        Assert.That(AssetPreprocessorRegistry.TryPreprocess(path, LocalFileSystem.Instance, out byte[] data), Is.True);
        Assert.That(data, Is.EqualTo("payload"u8.ToArray()));
    }

    [Test]
    public void Context_resolver_reads_app_info_and_game_name()
    {
        string root = Path.Join(_root, "MyGame");
        string data = Path.Join(root, "MyGame_Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Join(data, "app.info"), "MyCompany\nMyProduct\n");

        PreprocessorGameContext context = PreprocessorGameContextResolver.Discover([root], LocalFileSystem.Instance);

        Assert.That(context.CompanyName, Is.EqualTo("MyCompany"));
        Assert.That(context.ProductName, Is.EqualTo("MyProduct"));
        Assert.That(context.GameName, Is.EqualTo("MyGame"));
        Assert.That(context.DataPath, Is.EqualTo(data));
        Assert.That(context.RootPath, Is.EqualTo(root));
    }

    [Test]
    public void Empty_context_cannot_satisfy_a_strict_restriction()
    {
        Assert.That(PreprocessorGameContext.Empty.Matches(productName: "TargetGame"), Is.False);
        Assert.That(PreprocessorGameContext.Empty.Matches(unityVersionPrefix: "2021.3"), Is.False);
        Assert.That(PreprocessorGameContext.Empty.Matches(), Is.True);
    }

    [Test]
    public void Loader_discovers_plugin_types_in_a_real_dll()
    {
        string directory = CompilePluginAssembly();
        string pluginRoot = Path.Join(_root, "PreprocessorsPlugins");
        string pluginFolder = Path.Join(pluginRoot, "CompiledPreprocessorPlugin");
        Directory.CreateDirectory(pluginFolder);
        File.Move(Path.Join(directory, "CompiledPreprocessorPlugin.dll"),
            Path.Join(pluginFolder, "CompiledPreprocessorPlugin.dll"));

        IReadOnlyList<IAssetPreprocessor> plugins = PreprocessorPluginLoader.LoadAll([pluginRoot]);

        Assert.That(plugins.Select(static p => p.Name), Is.EqualTo(new[] { "compiled" }));
    }

    private string WriteFile(string name, byte[] content)
    {
        string path = Path.Join(_root, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>用 Roslyn 现场编译一个插件 DLL，验证 ALC 加载和类型识别。</summary>
    private string CompilePluginAssembly()
    {
        const string source = """
            using System;
            using AssetRipperPatcher.Preprocessing;

            public sealed class CompiledPreprocessor : AssetPreprocessor
            {
                public override string Name => "compiled";
                public override bool CanProcess(string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context) => true;
                public override byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context) => data;
            }
            """;

        IEnumerable<MetadataReference> references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(AssetPreprocessor).Assembly.Location));

        CSharpCompilation compilation = CSharpCompilation.Create(
            "CompiledPreprocessorPlugin",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using MemoryStream assembly = new();
        EmitResult result = compilation.Emit(assembly);
        Assert.That(result.Success, Is.True,
            "插件源码编译失败:\n" + string.Join("\n", result.Diagnostics));

        string directory = Path.Join(_root, "plugins");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Join(directory, "CompiledPreprocessorPlugin.dll"), assembly.ToArray());
        return directory;
    }

    private sealed class StripMagicPreprocessor(int priority = 0) : AssetPreprocessor
    {
        public int ProbeCount { get; private set; }

        public int ProcessCount { get; private set; }

        public override string Name => "strip-magic";

        public override int Priority => priority;

        public override bool CanProcess(string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context)
        {
            ProbeCount++;
            return header.StartsWith(Magic);
        }

        public override byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context)
        {
            ProcessCount++;
            return data[Magic.Length..];
        }
    }

    private sealed class NullPreprocessor(int priority) : AssetPreprocessor
    {
        public int ProcessCount { get; private set; }

        public override string Name => "returns-null";

        public override int Priority => priority;

        public override bool CanProcess(string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context)
            => header.StartsWith(Magic);

        public override byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context)
        {
            ProcessCount++;
            return null;
        }
    }

    private sealed class ThrowingPreprocessor(int priority) : AssetPreprocessor
    {
        public override string Name => "throws";

        public override int Priority => priority;

        public override bool CanProcess(string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context)
            => true;

        public override byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context)
            => throw new InvalidOperationException("boom");
    }

    private sealed class RestrictedPreprocessor : AssetPreprocessor
    {
        public override string Name => "restricted";

        public override string? SupportedUnityVersion => "2021.3";

        public override string? SupportedProductName => "TargetGame";

        public override string? SupportedCompanyName => "TargetCompany";

        public override bool CanProcess(string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context)
            => context.Matches(unityVersionPrefix: "2021.3", productName: "TargetGame", companyName: "TargetCompany")
                && header.StartsWith(Magic);

        public override byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context)
            => data[Magic.Length..];
    }
}
