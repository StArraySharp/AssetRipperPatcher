# AssetRipperPatcher

给 [AssetRipper](https://github.com/AssetRipper/AssetRipper) 打补丁的导出增强工具。
在 AssetRipper 的导出流程上挂钩（[Harmony](https://github.com/pardeike/Harmony)），
修复它开源版导出的 Unity 工程里那些「能打开但跑不起来 / 显示不正确」的问题。

## 它解决什么

AssetRipper 把 Unity 游戏的资源「搬」成可编辑工程，但它是**数据搬运**，不是**语义还原**。
很多资源依赖编辑器在导入时重新计算的东西，搬运过来就是错的或缺失的。本项目补齐这些：

| 补丁 | 修复的问题 |
|---|---|
| **Shader** | 用内置反编译器（[ShaderRipper](ShaderRipper)）替代占位 shader，输出可编译的 HLSL/GLSL；`--shader-asm` / 设置页开关可额外保留原始 DXBC（补回 RDEF）与 GLSL |
| **Sprite 网格** | Tight 网格缺失时，用移植自 Unity 的 `SpriteMeshGenerator` 重新生成 vertices/indices |
| **Sprite 轮廓** | 修复 `outline` / `physicsShape` 坐标系错位、`m_Pivot` 越界、Single/Multiple 模式误判 |
| **纯 alpha 纹理** | `Alpha8` 纹理导出成白底透明图，而不是全黑 |
| **旧版动态字体** | 导出时按字体名查找本机 Windows `.ttf` / `.otf`，通过 `TrueTypeFontImporter` 导出并关联字体引用，找不到源字体时输出日志 |
| **TMP 字体重建** | 导出阶段用内置 FreeType 从源字体重建字形与 SDF 图集，更新材质引用 |
| **MonoBehaviour 容错** | 仅对读取失败的普通脚本保留已读字段；带托管引用注册表的结构由 AR 处理，并对重复日志限流 |
| **TypeTree 容错** | 仅在 AR 读取失败后逐字段恢复。Unity 6 的 `PlayerSettings` 尾部 4 字节由 AR 处理 |
| **Player Settings** | 兼容 Unity 6 新增的 iOS 温控字段，恢复公司名、产品名和版本号。缺失的名称从 `app.info` 补充，Windows 默认图标从游戏 EXE 提取 |
| **资源去重** | 合并同名且序列化数据、流式数据及依赖一致的资源，将引用指向保留资源的 GUID 和 fileID |
| **Addressables 清单与分组** | 从 `StreamingAssets/aa` 下的本地 catalog 导出资源地址、查询键、内部路径和 Bundle 依赖，并生成 Unity 编辑器重建工具 |
| **预处理插件** | 资源整体被加密时，用 `PreprocessorsPlugins/<插件名>/` 里的插件在导入前解密（[说明](docs/preprocessor-plugins.md)） |
| **原生插件 / 包清单** | 补齐 `Plugins/` 与 `Packages/manifest.json` 里缺失的条目，桌面原生插件按系统和 CPU 启用 Editor，移动端专用插件仍排除 Editor |

## 用法

```bash
# 命令行导出（会应用全部补丁）
AssetRipperPatcher <游戏路径> <输出目录>

# 使用相同的种子多次导出，保持资源和脚本 GUID 一致
AssetRipperPatcher <游戏路径> <输出目录> --guid-seed 12345

# 只导出指定类型（类名匹配，支持 * 通配）
AssetRipperPatcher <游戏路径> <输出目录> --only Sprite,Texture2D
AssetRipperPatcher <游戏路径> <输出目录> --only Sprite*

# 对上次的输出目录增量更新，保留手动编辑
AssetRipperPatcher <游戏路径> <输出目录> --incremental

# 组合条件定向导出，默认跟随依赖。加 --only-strict 可仅保留命中的导出集合
AssetRipperPatcher <游戏路径> <输出目录> --only Shader --asset-name "ADOFAI/*"
AssetRipperPatcher <游戏路径> <输出目录> --collection globalgamemanagers.assets --path-id 6
AssetRipperPatcher <游戏路径> <输出目录> --asset-path "Assets/Resources/*"

# 从 Alpha 大于 128 的像素生成精灵轮廓
AssetRipperPatcher <游戏路径> <输出目录> --sprite-alpha-tolerance 128

# 另外保留每个编译产物的原始 DXBC 二进制（补回 RDEF）和 GLSL 文本，
# 放在 shader 旁边的 <名字>_asm/<平台>/ 下
AssetRipperPatcher <游戏路径> <输出目录> --shader-asm

# 加载加密资源预处理插件（也可以把插件目录放进程序目录的 PreprocessorsPlugins/）
AssetRipperPatcher <游戏路径> <输出目录> --preprocessor D:\Plugins\MyDecryptor.dll

# 本次运行禁用预处理插件
AssetRipperPatcher <游戏路径> <输出目录> --no-preprocessors

# 插件默认从程序目录的 PreprocessorsPlugins/<插件名>/<插件名>.dll 自动加载；
# 通用模板见 plugins/SampleXorDecrypt（游戏专用插件建议本地保留、不提交）。

# 不带参数则打开新的桌面界面（Photino 原生窗口）
AssetRipperPatcher

# 调试界面：固定端口 + 不自动开窗口，用浏览器访问
AssetRipperPatcher --web --port 5199 --no-open

# 回退到 AssetRipper 原版 Web UI
AssetRipperPatcher --legacy-ui
```

### 桌面界面

默认启动的是基于 **Photino.NET + Fluent 2** 的桌面界面：

- 原生窗口里跑 WebView2，后端是进程内的 Kestrel（只绑定 `127.0.0.1`）
- 前端是原生 HTML/CSS/JS + [Fluent 2 web components](https://github.com/microsoft/fluentui)，无框架
- 数据走 `/api/*` 的 JSON 端点，图片/音频/模型/字体走二进制端点

两者共用同一套 HTTP 端点，所以**任何界面问题都可以用 `--web` 在浏览器里复现**并用 DevTools 调试。

界面特性：

- **导出选中资源**。右键资源行可选文件格式和输出目录。按住 Ctrl 逐项选择、Shift 连选，也可点击工具栏中的「导出选中资源」。切换筛选条件会保留选择，混选时可在弹窗中限定资源类型。选 Unity 工程会默认勾选依赖，独立文件也可选择附带依赖。同名独立文件自动编号，MonoScript 的 C# 选项仅生成脚本骨架。
- **查找和依赖**。搜索框支持名称、类型、路径、集合和 `id:6` 精确查询。PathID 在不同集合中可能重复。打开详情的「依赖」页可查看直接依赖和反向引用，点击条目逐级跳转或返回。首次查看反向引用时会建立索引。
- **增量导出**。选择上次包含 `ExportedProject` 的输出目录。增量模式启用确定性 GUID，在相邻临时目录生成结果，再按 `.arp-files.json` 中的内容摘要合并。未变文件保留时间戳。无法确认来源的不同文件和本地修改会保留，路径写入 `.arp-conflicts.json`。不会清理旧资源，需要为临时结果预留空间。选中资源导出 Unity 工程或使用上述名称、路径、集合、PathID 筛选时会自动启用增量模式。单独使用 `--only` 时请显式加 `--incremental` 以保留原目录。
- **引用检查**。默认扫描本次生成的 Unity YAML，修复可确认的主对象 fileID 和脚本引用。缺失脚本按至少三个序列化字段的完整集合匹配有效样本，存在多个候选时保留原值。修复和未解析项记录在 `ARP-References.json`。可用 `--no-repair-references` 关闭检查，增量模式仍会沿用同路径已有的 GUID。
- **动画绑定还原**。自动从 Transform 层级、组件字段和已有曲线恢复可唯一匹配的路径和属性，找不到候选或发生哈希冲突时保留占位符。
- **中英双语**：右上角按钮切换，文案由后端 `/api/text` 统一下发（选项显示名与说明同源），语言状态存在后端
- **原生文件选择器**：选择游戏目录/输出目录走 [NativeFileDialog](https://github.com/StArraySharp/NativeFileDialog) 的系统对话框，不依赖 WebView2 的文件 API
- **设置项说明**：每个下拉选项选中后会显示该值的作用（复刻原版 WebUI 的 option-description 行为）
- **窄窗口适配**：960×640 起所有视图可用，资源详情面板在窄屏下变为可关闭的下方抽屉

| 参数 | 作用 |
|---|---|
| `--web` | 不创建原生窗口，改用默认浏览器打开 |
| `--port <N>` | 固定监听端口（默认 0 = 随机空闲端口） |
| `--no-open` | 不自动打开窗口或浏览器（配合 `--web` 可当后台服务跑） |
| `--legacy-ui` | 回退到 AssetRipper 原版 Web UI |

WebView2 缺失时会自动降级到浏览器模式，不会静默崩溃。

导出配置读程序目录下的 `AssetRipper.Settings.json`，命令行与 Web UI 共用同一份。
**文件不存在时会自动创建**，并写入一组面向「导出可编辑 Unity 工程」的默认值：

| 设置项 | 默认值 | 原因 |
|---|---|---|
| `SpriteExportMode` | `Native` | 把网格/轮廓写进 `.meta`；`Yaml` 模式只产出 `.asset`，importer 里 outline 为空 |
| `TextExportMode` | `Txt` | 文本资源导出成可直接阅读的纯文本，而不是 `.bytes` |
| `Processing.EnablePrefabOutlining` | `true` | 在 Unity 2018.3 及更新版本的场景中，将匹配的层级还原为预制件实例 |
| `SaveSettingsToDisk` | `true` | 之后每次启动沿用同一份配置 |

文件已存在时不会覆盖，尊重手动修改。

**设置 → 导出 → 导出后移除所有 Unity 包 DLL** 默认关闭。开启后会检查整个 `Assets` 下的托管程序集，移除已识别的 Unity 包 DLL 和配套的 `.meta`、`.pdb`、`.xml`、`.dll.mdb`，并将包依赖补入 `Packages/manifest.json`。原生插件和未匹配的程序集保留。仍有脚本引用的包 DLL 也会被移除，找不到包内对应源码时可能出现 Missing Script。命令行使用 `--remove-packaged-dlls` 开启，或用 `--no-remove-packaged-dlls` 临时关闭。

在导入前打开 **设置 → 导出 → 确定性 GUID**，指定 **GUID 种子**（0–2147483647，默认 0）。此功能默认关闭。命令行使用 `--deterministic-guid` 沿用已保存的种子，或使用 `--guid-seed 12345` 同时开启并指定本次种子。启用保存设置后，开关和种子写入 `AssetRipperPatcher.Settings.json`。

相同输入和种子可跨输出目录复用 GUID。普通资源按来源、类型和 PathID 区分，脚本按程序集、命名空间和类名区分。缺少原始 GUID 的场景按场景路径生成，反编译生成的辅助脚本按相对路径补齐 .meta。保留已有的场景 GUID、Unity 内置资源与包引用。更换种子、改变源文件标识或升级游戏导致 PathID 重排时，生成的 GUID 可能变化。此选项不恢复原始工程的随机 GUID。

预制件重建会优先复用匹配的现有 `.prefab`，也可以从多处重复的场景层级生成 `.prefab`。实例保留各自的名称、根节点变换和引用。可在 **设置 → 导入 → 重建预制件** 中关闭，下次导入时生效。

TMP 字体在导出阶段自动重建，FreeType 及其原生库随程序分发。导出器读取可解析的源 `.ttf` / `.otf`，重建字符表、字形表和图集，并更新字体材质及材质预设的图集引用。识别到的标准 TMP 字体着色器会使用程序内附的源文件，写入 `Assets/AssetRipperPatcher/TMP Shaders`。字体资源的 GUID 与 fileID 保持稳定。动态字体会补入导出场景和 Prefab 文本中的字符。无法唯一定位源字体时，保留字形和图集，仍为主材质和同图集预设替换已识别的标准 TMP 着色器，以便回退字体正常渲染。源字体无法覆盖静态字体字符集或数据格式不受支持时，保留原资源并输出 `[TMP]` 日志。FreeType 的字形栅格化和 SDF 边缘可能与 Unity FontEngine 有细微差异。

在 **设置 → 实验性 → 资源去重** 中开启后，导出会合并匹配的纹理、材质、网格、音频等资源。同一 Unity 正式发布系列的不同补丁版本可以参与比较。普通纹理及其非图集 Sprite、字体及其生成的子资源都可以整组去重。不同的 Resources 或 AssetBundle 查找路径会分别保留。导出文件名的 `_0` 后缀表示同目录有同名文件，导入设置或依赖不同的资源也可能带此后缀。

检测到本地 Addressables catalog 时，Unity 工程导出会在 `AuxiliaryFiles/addressables_catalog.json` 写出资源清单。支持二进制 catalog v2/v3 和紧凑 JSON catalog。清单保留所有可读的查找键（包括构建保留的标签和 GUID）、内部路径、类型以及 Bundle 依赖。运行时路径变量按原样记录。原始编辑器分组及构建时省略的键无法从清单恢复。清单也会记录识别失败的 catalog 和原因。

**设置 → 导出 → 重建 Addressables 分组** 默认开启。命令行可用 `--rebuild-addressables` 启用或 `--no-rebuild-addressables` 仅保留清单。存在可恢复条目时，Ripper 会在 `Assets/Editor/AssetRipperAddressables` 生成编辑器工具。Unity 6 工程缺少 Addressables 包时会补入依赖，旧版工程请先安装兼容的包。首次导入且尚无 Addressables 设置时会自动创建分组。已有设置时可通过 **Tools → AssetRipper → 重建 Addressables 分组** 手动补缺。

工具从主 Bundle 名推断组名，用 catalog 地址和导出工程的实际资源 GUID 建立引用，将保留的其他字符串键作为候选标签。无法匹配的资源、冲突项和特殊目录下的资源会跳过。现有条目和分组保留。工具不还原原始构建选项，也不会自动构建 Bundle。

在桌面界面或 `--web` 的 **设置 → 导出 → 精灵轮廓 Alpha 容差** 中，导入前可输入 `0` 到 `254` 的整数。显式设置时，只有 Alpha 严格大于该值的像素才参与从纹理生成轮廓。留空时沿用自动回退（`200 → 128 → 0`）。缺失的 Tight 网格继续使用原有阈值 `0`。

启用「保存设置到磁盘」时，`Export.SpriteAlphaTolerance` 和 `Export.ShaderAsm` 保存在同目录的 `AssetRipperPatcher.Settings.json`。显式 CLI 选项优先于持久化值。

## 构建

需要 .NET 11 SDK。

```bash
dotnet build AssetRipperPatcher.slnx
dotnet test  AssetRipperPatcher.slnx
```

依赖两个同级目录的仓库（都以 git submodule 引入，克隆后需要 `git submodule update --init --recursive`）：

- `AssetRipper/` —— 上游本体，固定到 2.1.0（`31e76f4cd`）
- `ShaderRipper/` —— shader 反编译器，固定到 `60b3c98`（基于 `v1.2.6`）

## 结构

```
AssetRipperPatcher/
  Patches/          每个补丁一个文件，用 [PatchMethod] 注解声明目标
  Patching/         注解、注册器、确定性重载排序
  Preprocessing/    预处理插件注册表 + 插件加载器 + 游戏身份提取
  PreprocessorsPlugins/  预处理插件投放目录（每个子目录一个插件，随程序分发）
  Sprites/          移植自 Unity 的 SpriteUtility + SpriteMeshGenerator
  Shader/           shader 导出器
  Api/              新桌面界面的 JSON 端点（资源/设置/日志/导入导出/文案/对话框）
  WebUi/            Photino 宿主 + wwwroot 前端资源
    wwwroot/        HTML/CSS/JS，lib/fluent.js 是打包好的 Fluent 2 组件
    ui/             前端构建入口（仅在升级 Fluent 时需要 npm install）
AssetRipperPatcher.Preprocessing/  插件公开契约（无依赖的小程序集）
plugins/SampleXorDecrypt/          预处理插件模板（通用示例，可复制成游戏专用插件）
AssetRipperPatcher.Tools/   Roslyn 分析器：编译期校验 [PatchMethod] 注解
AssetRipperPatcher.Tests/   运行期绑定自检 + 分析器回归 + 移植算法单测（NUnit）
tools/UnityPackageHarvester/ 开发期工具：抓 Unity 官方包，生成 UnityPackageCatalog.Generated.cs
```

### 重建前端 bundle

`WebUi/wwwroot/lib/fluent.js` 是已提交的构建产物，只有升级 Fluent 时才需要重新打包：

```bash
cd AssetRipperPatcher/WebUi/ui
npm install
npm run build      # -> ../wwwroot/lib/fluent.js
```

### Unity 包目录

`Assets/Plugins/` 里的裸 DLL 往往其实是某个 UPM 包的产物（TextMeshPro、Newtonsoft…）。
把 DLL 换成 `manifest.json` 里的包依赖能避免 CS0433，但**包内程序集的 GUID 是
Unity 导入时随机生成的**——删掉 DLL 会让所有指向它的 `m_Script` 变成
`Missing (Mono Script)`，而且不可恢复。

解决办法是用包内 `.cs.meta` 的 GUID（打包时固定）替换掉引用。数据由
`tools/UnityPackageHarvester` 从 `https://packages.unity.com` 的 tarball 里解出来，
写成 `List<UnityPackage>`：

```csharp
// UnityPackageCatalog.Generated.cs（自动生成）
new UnityPackage
{
    name = "com.unity.textmeshpro",
    version = "3.0.9",
    ...
    asmdefs =
    [
        new AsmDef
        {
            name = "Unity.TextMeshPro",
            types =
            [
                new ScriptType { @namespace = "TMPro", name = "TextMeshPro",
                                 guid = UnityGuid.Parse("9541d86e2fd84c1d9990edf0852d74ab") },
            ],
        },
    ],
}
```

查询与哈希都复用 AssetRipper 自己的实现（`ScriptHashing`、`UnityGuid`），
两边永远一致。重新生成：

```bash
dotnet run --project tools/UnityPackageHarvester        # 全量（约 8 分钟）
dotnet run --project tools/UnityPackageHarvester -- --only com.unity.ugui@3.0.0-exp.4
```

`tools/unity-packages.txt` 是包名清单，支持 `name@version` 显式 pin
（UGUI 只有 exp 版，否则会被「只用正式版」的规则跳过）。

#### UGUI 2.0+ 已经自带 TextMeshPro

Unity 2023.2 起 `com.unity.ugui` **2.0+** 内置了 TextMeshPro。同时再装
`com.unity.textmeshpro` 会让两个包各带一份 `Unity.TextMeshPro.dll`，报 CS0433
「类型在多个程序集中存在」。所以：

- 注入 `manifest.json` 时，UGUI 版本 ≥ 2.0 会剔除 `com.unity.textmeshpro`
  （见 `UnityPackageCatalog.RemoveSuperseded`）；
- 「裸 DLL 换包」时，同一程序集有多家提供者会优先挑聚合包（`ChooseProvider`）；
- 登记这条关系的表是 `UnityPackageCatalog.MergeRules`，未来别的包合并时加一行即可。

#### 注册表里只有实验版时怎么处理

Unity 官方注册表有时只公开预发布版本——`com.unity.ugui` 就只列了 `3.0.0-exp.4`，
而它在真实工程里是编辑器内置模块：`2.0.0`、`1.0.0` 在公共源上实测都是 **404**。
把 `3.0.0-exp.4` 写进 `manifest.json` 会让工程装不上这个包。

`UnityPackageCatalog.TryGetStableVersion` 统一处理：版本形如 `x.0.0-预发布后缀`
且 `x ≥ 2` 时降到 `(x-1).0.0`。

| 输入 | 输出 |
|---|---|
| `3.0.0-exp.4` | `2.0.0` |
| `3.0.0-pre.15` | `2.0.0` |
| `2.0.0-pre.1` | `1.0.0` |
| `1.0.0-exp.1` | `1.0.0-exp.1`（不处理） |
| `3.0.9` / `3.1.0-exp.1` / `1.0.0` | 原样 |

`1.0.0` 是 Unity 内置包的通用占位版本（`com.unity.modules.*` 全是它），
降到 `0.0.0` 没有意义，所以不处理。

### 补丁声明方式

补丁目标用注解声明，编译期由分析器校验、运行期由注册器绑定，**两侧共用同一份声明**：

```csharp
[PatchMethod(typeof(ExportHandler), nameof(ExportHandler.Export), PatchType = PatchType.Postfix)]
public static void DoSomething(GameData gameData, string outputPath, FileSystem fileSystem) { ... }
```

分析器会检查目标是否存在、重载索引是否越界、参数注入是否符合 Harmony 规则
（HRP001/002/003/…）。绑定失败在启动时直接抛异常，不静默跳过。

## 说明

本项目为个人使用而维护，不保证对任意游戏通用。补丁的坐标/数值换算都基于对
具体游戏数据的逆向分析，遇到新游戏可能需要重新校准。

## 文档

- [JSON API](docs/json-api.md) —— 后端接口，也是脚本化调用的入口
- [预处理插件](docs/preprocessor-plugins.md) —— 加密资源的插件契约与构建方式
- [第三方声明](docs/THIRD-PARTY-NOTICES.md) —— 链接/内嵌的组件与各自许可

## License

本项目以 [GPL-3.0](License) 发布，与上游 AssetRipper 一致。

<a name="shaderripper"></a>**关于 ShaderRipper。** shader 反编译链接了
[ShaderRipper](https://github.com/StArraySharp/ShaderRipper)（Apache-2.0）。
Apache-2.0 与 GPL-3.0 本身不兼容（前者的专利终止与赔偿条款构成 GPL-3.0 §7
禁止的附加限制），所以 ShaderRipper 附带一份
[GPL-3.0 链接例外](ShaderRipper/LICENSE-EXCEPTION)：允许把它与 GPL-3.0 作品
链接，并以 GPL-3.0 分发合并结果，而 ShaderRipper 自身仍是 Apache-2.0。

发布二进制时，`licenses/` 目录下会随附 GPL-3.0 全文、Apache-2.0 全文、
该例外条款以及第三方声明 —— 分发时请保留整个目录。
