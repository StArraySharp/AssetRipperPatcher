# PreprocessorsPlugins

Drop preprocessing plugin folders here to decrypt game resources before
AssetRipper reads them.

Layout: **one subdirectory = one plugin**.

```text
PreprocessorsPlugins/
  MyGameXorDecrypt/
    MyGameXorDecrypt.dll
    (optional dependencies)
  AnotherGameAesDecrypt/
    AnotherGameAesDecrypt.dll
```

A plugin is a .NET 10 class library that references
`AssetRipperPatcher.Preprocessing.dll` and contains a public (or internal)
parameterless class implementing `IAssetPreprocessor` / extending
`AssetPreprocessor`.

```csharp
using AssetRipperPatcher.Preprocessing;

public sealed class MyGameXorDecrypt : AssetPreprocessor
{
    private static readonly byte[] Magic = "ENC1"u8.ToArray();

    public override string Name => "MyGame XOR decrypt";

    // 可选：宿主会在 IsCompatible 里检查「已知字段不匹配就拒绝」。
    public override string? SupportedUnityVersion => "2021.3";
    public override string? SupportedProductName => "MyGame";
    public override string? SupportedCompanyName => "MyCompany";

    public override bool CanProcess(
        string filePath, ReadOnlySpan<byte> header, PreprocessorGameContext context)
    {
        // 严格匹配：产品/公司/版本对不上，或上下文里缺这些字段，都不处理。
        return context.Matches(
                   unityVersionPrefix: "2021.3",
                   productName: "MyGame",
                   companyName: "MyCompany")
               && header.StartsWith(Magic);
    }

    public override byte[]? Process(string filePath, byte[] data, PreprocessorGameContext context)
    {
        byte[] result = (byte[])data.Clone();
        for (int i = 4; i < result.Length; i++)
        {
            result[i] ^= 0x5A;
        }
        return result;
    }
}
```

Plugins are loaded automatically at startup. `CanProcess` only sees the first
4 KB and must be fast. `Process` receives the whole file and returns `null`
when it decides not to handle it.

`PreprocessorGameContext` is filled from the game directory name,
`<Game>_Data/app.info` (company and product name), `UnityPlayer.dll` version,
and the platform structure's Unity version. Fields can be `null` on unusual
layouts; `context.Matches(...)` treats unknown values as "not a match".

See `docs/preprocessor-plugins.md` in the repository for the full contract,
loading rules, and a build command. Plugins are executable code: only install
plugins you trust.
