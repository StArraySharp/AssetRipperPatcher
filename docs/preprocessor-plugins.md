# 预处理插件（加密资源解密）

某些 Unity 游戏会把 `resources.assets`、`level0`、`globalgamemanagers` 或
`data.unity3d` 整体加密/异或。AssetRipper 通过文件头魔数识别格式，加密后这些文件
会被当成未知资源，导入结果里自然什么都读不到。

预处理插件系统在 AssetRipper 读取文件**之前**提供一个挂钩点：插件识别出自己认识
的加密格式并返回解密后的字节，后面的解析流程完全不用改。

## 目录与加载规则

默认目录是**程序所在目录**下的 `PreprocessorsPlugins`，其下**每个子目录就是一个
插件**：

```text
AssetRipperPatcher.exe
PreprocessorsPlugins/
  MyGameXorDecrypt/
    MyGameXorDecrypt.dll
    MyGameXorDecrypt.deps.json   （可选）
    SomeCryptoLib.dll            （可选依赖）
  AnotherGameAesDecrypt/
    AnotherGameAesDecrypt.dll
```

启动时自动扫描并加载，每个插件 DLL 在独立的 `AssemblyLoadContext` 中运行，
依赖优先从插件自己的子目录解析。子目录里可以放多个 DLL（例如主插件 + 私有依赖）；
契约程序集 `AssetRipperPatcher.Preprocessing.dll` 始终与宿主共享。

| 来源 | 说明 |
|---|---|
| `<程序目录>/PreprocessorsPlugins/<插件名>/<插件名>.dll` | 默认位置，启动时自动加载。 |
| `--preprocessor <文件或目录>` | 追加一个插件 DLL，或扫描一个目录。可重复。 |
| `--no-preprocessors` | 本次运行禁用所有预处理插件。 |
| 设置页 → 导入 → 预处理插件 | 持久化总开关，写入 `AssetRipperPatcher.Settings.json`。 |

兼容两种额外写法：直接把 DLL 放在 `PreprocessorsPlugins/` 根下，或者让
`--preprocessor` 指向一个装 DLL 的插件目录。

插件按 `Priority` 从大到小、再按 `Name` 排序。宿主先读取文件头（前 4 KB），
对每个插件依次调用 `IsCompatible` 和 `CanProcess`；只有都返回 `true` 的插件才会
收到完整文件内容并调用 `Process`。`Process` 返回 `null` 表示「不处理」，宿主继续
尝试下一个匹配插件；抛异常会被捕获并记录，不会中断整个导入。

## 游戏身份与自我保护

同一个解密算法被别的游戏误触发可能直接写出错误数据。宿主会在导入开始时尽量早地
构造 `PreprocessorGameContext`，插件应据此限制适用范围：

| 字段 | 来源 |
|---|---|
| `GameName` | `<Game>_Data` 的目录名 / 可执行文件名。 |
| `CompanyName` | `<Game>_Data/app.info` 第一行。 |
| `ProductName` | `<Game>_Data/app.info` 第二行。 |
| `UnityVersion` | 平台结构探测到的版本，或 `UnityPlayer.dll` 文件版本、`globalgamemanagers` 头。 |
| `RootPath` / `DataPath` | 游戏根目录与数据目录。 |

`app.info` 在多数桌面 Unity 游戏里都存在，格式是两行文本（公司名、产品名）。
字段拿不到时为 `null`。`context.Matches(...)` 是**严格匹配**：传了限制项但上下文
里没有对应值时返回 `false`，从而避免在身份未知的游戏上误用。

## 插件契约

引用 `AssetRipperPatcher.Preprocessing.dll`（源码在
`AssetRipperPatcher.Preprocessing/`），实现 `IAssetPreprocessor`，或继承
`AssetPreprocessor`。推荐同时写死 `SupportedUnityVersion` /
`SupportedProductName` / `SupportedCompanyName`，并在 `CanProcess` 里再用
`context.Matches` 做一次严格检查：

```csharp
using AssetRipperPatcher.Preprocessing;

public sealed class MyGameXorDecrypt : AssetPreprocessor
{
    private static readonly byte[] Magic = "ENC1"u8.ToArray();

    public override string Name => "MyGame XOR decrypt";

    public override string? SupportedUnityVersion => "2021.3";
    public override string? SupportedProductName => "MyGame";
    public override string? SupportedCompanyName => "MyCompany";

    public override bool CanProcess(
        string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context)
    {
        return context.Matches(
                   unityVersionPrefix: "2021.3",
                   productName: "MyGame",
                   companyName: "MyCompany")
               && header.StartsWith(Magic);
    }

    public override byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context)
    {
        byte[] result = (byte[])data.Clone();
        for (int i = Magic.Length; i < result.Length; i++)
        {
            result[i] ^= 0x5A;
        }
        return result;
    }
}
```

如果需要多档优先级，重写 `Priority`（默认 `0`，越大越先执行）。

> 基类里的 `Supported*` 属性是「已知字段不匹配就拒绝、未知字段放行」的宽松检查，
> 用来兜底；`context.Matches(...)` 是失败关闭的严格检查。需要绝对防止误用时，
> 在 `CanProcess` 里使用后者。

## 构建插件

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="path/to/AssetRipperPatcher.Preprocessing/AssetRipperPatcher.Preprocessing.csproj" />
  </ItemGroup>
</Project>
```

```bash
dotnet build -c Release
# 把整个输出目录复制成 PreprocessorsPlugins/MyGameXorDecrypt/
```

或者不复制，直接：

```bash
AssetRipperPatcher <游戏路径> <输出目录> --preprocessor path/to/MyGameXorDecrypt.dll
```

## 示例模板：SampleXorDecrypt

仓库里的 [`plugins/SampleXorDecrypt`](../plugins/SampleXorDecrypt) 是一个可构建的通用模板：
它演示了「只加密文件头」的 XOR 插件怎么写，包括文件头探测、`Process` 返回新数组、
以及用 `context.Matches(...)` 锁定 Unity 版本 / 产品名 / 厂商名。

模板里的密钥、魔数、产品名都是占位值，直接安装不会解密任何真实游戏。复制整个目录
（例如 `plugins/MyGameXorDecrypt`）再替换占位值即可。游戏专用插件默认被
`.gitignore` 忽略，只有模板本身会进入版本库。

## 会被挂钩的位置| 挂钩点 | 作用 |
|---|---|
| `GameStructure.Load` | 平台探测前从路径、`app.info`、`UnityPlayer.dll` 提取游戏身份。 |
| `GameStructure.InitializeGameCollection` | 平台结构建立后补充 Unity 版本、数据目录等。 |
| `SchemeReader.LoadFile` | 正式加载文件时用解密后的字节替代原始内容。 |
| `BundleHeader.IsBundleHeader` | 让 StreamingAssets 里的加密 bundle 仍能被收集。 |
| `SerializedFile.IsSerializedFile(string, FileSystem)` | 按文件头扫描 serialized file 的平台仍能识别加密文件。 |
| `SerializedFile.FromFile` | 读取 `globalgamemanagers` 版本信息时先解密。 |
| `PlatformGameStructure.GetUnityVersionFromBundleFile` | 加密 `data.unity3d` 的版本探测。 |

## 注意事项

- **插件是任意代码。** 只安装你信任的 DLL；它和 AssetRipperPatcher 同进程运行。
- `CanProcess` 会把目录里每个候选文件都问一遍，务必只做文件头比较，别读全文件。
- `Process` 必须返回新数组，不要原地修改传入的 `data`。
- 目前只处理「整个文件被加密」的情况。AssetBundle 内部条目单独加密、以及
  `Managed/*.dll` 加密，需要另外的挂钩点。
- 插件 DLL 不支持热卸载；换插件后重启程序即可。
