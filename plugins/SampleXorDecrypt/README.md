# SampleXorDecrypt

预处理器插件的**通用示例/模板**。它演示了：

- 如何实现 `AssetPreprocessor`
- 如何只用文件头快速判断「这个文件是否被我处理」
- 如何用 `PreprocessorGameContext.Matches` 锁定 Unity 版本 / 产品名 / 厂商名
- 如何返回解密后的完整字节

> 下面的密钥、明文魔数、产品名、公司名都是占位值。直接安装这个示例不会解密
> 任何真实游戏；复制目录后把占位值换成目标游戏的数据即可。

## 复制成自己的插件

```bash
cp -r plugins/SampleXorDecrypt plugins/MyGameXorDecrypt
```

修改：

1. 文件/项目名改成 `MyGameXorDecrypt`。
2. `XorKey` 换成游戏脚本/程序集里提取的密钥。
3. `ExpectedMagic` 换成解密后应出现的魔数（AssetBundle 通常是 `UnityFS\0`）。
4. `EncryptedHeadLength` 换成实际加密的头部长度。
5. `SupportedUnityVersion` / `SupportedProductName` / `SupportedCompanyName`
   换成目标游戏的值。

## 构建与安装

```bash
dotnet build plugins/MyGameXorDecrypt -c Release
```

把生成的 `MyGameXorDecrypt.dll`（以及同目录依赖 DLL，如果有）放进：

```text
<AssetRipperPatcher 所在目录>/PreprocessorsPlugins/MyGameXorDecrypt/
```

启动 AssetRipperPatcher 时会自动加载。也可以在命令行显式指定：

```bash
AssetRipperPatcher <游戏路径> <输出路径> `
  --preprocessor plugins/MyGameXorDecrypt/bin/Release/net10.0/MyGameXorDecrypt.dll
```

## 游戏身份从哪来

宿主会填 `PreprocessorGameContext`：

- `CompanyName` / `ProductName` ← `<Game>_Data/app.info` 前两行
- `UnityVersion` ← 平台探测结果、`UnityPlayer.dll` 版本或 `globalgamemanagers`
- `GameName` / `RootPath` / `DataPath` ← 目录结构

字段可能为 `null`。`context.Matches(...)` 是严格匹配：限制项确认不了就当不匹配，
所以拿不到产品名时不会误触发。
