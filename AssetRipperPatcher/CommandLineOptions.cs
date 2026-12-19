namespace AssetRipperPatcher;

/// <summary>
/// 命令行选项解析。只处理 patcher 自己的开关，其余参数原样留给 AssetRipper 的 Web 启动器。
/// </summary>
internal static class CommandLineOptions
{
    internal static bool Incremental;
    internal static bool RepairReferences = true;
    public const string OnlyOption = "--only";
    public const string OnlyStrictOption = "--only-strict";
    public const string RemovePackagedDllsOption = "--remove-packaged-dlls";
    public const string NoRemovePackagedDllsOption = "--no-remove-packaged-dlls";
    public const string ShaderAsmOption = "--shader-asm";
    public const string SpriteAlphaToleranceOption = "--sprite-alpha-tolerance";
    public const string PreprocessorOption = "--preprocessor";
    public const string NoPreprocessorsOption = "--no-preprocessors";
        public const string WebOption = "--web";
        public const string LegacyUiOption = "--legacy-ui";
        public const string PortOption = "--port";
        public const string NoOpenOption = "--no-open";

        private const string Usage =
            """
            Usage: AssetRipperPatcher <input> <output> [options]

              --incremental             Update changed files and preserve local edits.
              --no-repair-references    Disable post-export reference repair.
              --asset-name <pattern>    Match the asset name (* and ? wildcards).
              --asset-path <pattern>    Match the original or override path.
              --collection <pattern>    Restrict matches to a source collection.
              --path-id <long>          Match an exact signed PathID.
              --only <Type[,Type...]>   Only export assets whose class name matches
                                        (case-insensitive, '*' wildcard), e.g.
                                          --only Sprite
                                          --only Sprite,Texture2D
                                          --only Sprite*
                                        Dependencies of the matches are exported too,
                                        so the project has no dangling references.

              --only-strict             Keep only the matched collections, without
                                        following references. Faster, but the output will
                                        contain dangling guid references.

              --sprite-alpha-tolerance <0-254>
                                        Set a fixed alpha cutoff for generated sprite outlines
                                        (pixel alpha must exceed it). Omit it to use the
                                        saved setting or automatic defaults.

              --remove-packaged-dlls    Remove all identified Unity package DLLs after export,
                                        including assemblies referenced by scripts.
              --no-remove-packaged-dlls Keep referenced package DLLs (default).
              --rebuild-addressables    Generate a Unity Editor tool to rebuild groups (default).
              --no-rebuild-addressables Export the Addressables catalog report only.
              --deterministic-guid      Stable resource and script GUIDs (saved seed or 0).
              --guid-seed <N>           Enable stable GUIDs with seed 0..2147483647.

              --shader-asm              Also write every compiled shader program next to
                                        the .shader, under <name>_asm/<platform>/:
                                        DXBC binaries with the RDEF reflection chunk
                                        restored, plus the original GLSL text.

              --preprocessor <path>     Load a preprocessing plugin (.dll), a plugin
                                        folder, or a directory of plugin folders.
                                        May be repeated. Default: the
                                        PreprocessorsPlugins folder next to the
                                        executable (one subdirectory per plugin).

              --no-preprocessors        Disable preprocessing plugins for this run.

            Without <input> <output> the desktop UI opens in a native window.

              --web                     Serve the UI and open it in the default browser
                                        instead of a native window (useful for DevTools).
              --legacy-ui               Launch the original AssetRipper web UI instead.
              --port <N>                Listen on a fixed port (default: any free port).
              --no-open                 Do not open a window or browser automatically.
            """;

    /// <summary>
    /// 解析并吃掉 <c>--only</c> 参数；返回剩余参数。
    /// </summary>
    public static string[] Apply(string[] args)
    {
        List<string> remaining = new(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h" or "/?")
            {
                Console.WriteLine(Usage);
                Environment.Exit(0);
                return [];
            }

            int eq = arg.IndexOf('=');
            string option = (eq < 0 ? arg : arg[..eq]).ToLowerInvariant();
            if (eq < 0 && option == "--incremental") { Incremental = true; continue; }
            if (eq < 0 && option == "--no-repair-references") { RepairReferences = false; continue; }
            if (option is "--asset-name" or "--asset-path" or "--collection" or "--path-id")
            {
                string value = arg.Contains('=') ? arg[(arg.IndexOf('=') + 1)..] : ++i < args.Length ? args[i] : "";
                if (string.IsNullOrWhiteSpace(value) || (eq < 0 && value.StartsWith("--", StringComparison.Ordinal)))
                    Fail($"{option} requires a value.");
                switch (option)
                {
                    case "--asset-name": Patches.AssetTypeFilterPatch.Name = value; break;
                    case "--asset-path": Patches.AssetTypeFilterPatch.PathPattern = value; break;
                    case "--collection": Patches.AssetTypeFilterPatch.Collection = value; break;
                    case "--path-id":
                        if (!long.TryParse(value, out var id)) Fail("Invalid signed PathID.");
                        Patches.AssetTypeFilterPatch.PathId = id;
                        break;
                }
                continue;
            }

            if (arg.Equals(OnlyOption, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    Fail($"{OnlyOption} requires a value");
                    return [];
                }
                string value = args[++i];
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                {
                    Fail($"{OnlyOption} requires a non-empty value");
                    return [];
                }
                AppState.CommandLineFilter = AppState.AssetFilter.Parse(value);
                Console.WriteLine($"[AssetFilter] --only '{value}'");
                continue;
            }

            if (arg.Equals(OnlyStrictOption, StringComparison.OrdinalIgnoreCase))
            {
                AppState.StrictOnly = true;
                Console.WriteLine($"[AssetFilter] {OnlyStrictOption}: dependencies will NOT be exported");
                continue;
            }

            if (arg.Equals(RemovePackagedDllsOption, StringComparison.OrdinalIgnoreCase)
                || arg.Equals(NoRemovePackagedDllsOption, StringComparison.OrdinalIgnoreCase))
            {
                AppState.RemovePackagedDlls = arg.Equals(RemovePackagedDllsOption, StringComparison.OrdinalIgnoreCase);
                AppState.RemovePackagedDllsFromCommandLine = true;
                Console.WriteLine($"[Plugins] Remove all Unity package DLLs: {AppState.RemovePackagedDlls}");
                continue;
            }

            if (arg.Equals(ShaderAsmOption, StringComparison.OrdinalIgnoreCase))
            {
                AppState.ShaderAsm = true;
                AppState.ShaderAsmFromCommandLine = true;
                Console.WriteLine($"[ShaderAsm] {ShaderAsmOption}: original DXBC/GLSL programs will be exported");
                continue;
            }

            if (arg.Equals(PreprocessorOption, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    Fail($"{PreprocessorOption} requires a file or directory path");
                    return [];
                }
                AddPreprocessorPath(args[++i]);
                continue;
            }

            if (arg.Equals(NoPreprocessorsOption, StringComparison.OrdinalIgnoreCase))
            {
                AppState.PreprocessorsEnabled = false;
                AppState.PreprocessorsFromCommandLine = true;
                Console.WriteLine($"[Preprocessors] {NoPreprocessorsOption}: preprocessing plugins are disabled");
                continue;
            }

                        if (arg.Equals(WebOption, StringComparison.OrdinalIgnoreCase))
                        {
                            AppState.OpenUiInBrowser = true;
                            continue;
                        }

                        if (arg.Equals(LegacyUiOption, StringComparison.OrdinalIgnoreCase))
                        {
                            AppState.UseLegacyUi = true;
                            continue;
                        }

                        if (arg.Equals(NoOpenOption, StringComparison.OrdinalIgnoreCase))
                        {
                            AppState.NoAutoOpen = true;
                            continue;
                        }

                        if (arg.Equals(PortOption, StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out int port) || port is < 0 or > 65535)
                            {
                                Fail($"{PortOption} requires a port number (0-65535)");
                                return [];
                            }
                            AppState.UiPort = port;
                            i++;
                            continue;
                        }

                        if (arg.StartsWith(PortOption + "=", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!int.TryParse(arg[(PortOption.Length + 1)..], out int port) || port is < 0 or > 65535)
                            {
                                Fail($"{PortOption} requires a port number (0-65535)");
                                return [];
                            }
                            AppState.UiPort = port;
                            continue;
                        }

            if (arg.Equals("--rebuild-addressables", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--no-rebuild-addressables", StringComparison.OrdinalIgnoreCase))
            {
                AppState.RebuildAddressables = arg.Equals("--rebuild-addressables", StringComparison.OrdinalIgnoreCase);
                AppState.RebuildAddressablesFromCommandLine = true;
                continue;
            }
            if (arg.Equals("--deterministic-guid", StringComparison.OrdinalIgnoreCase))
            {
                AppState.DeterministicGuid = AppState.DeterministicGuidFromCommandLine = true;
                continue;
            }
            if (option.Equals("--guid-seed", StringComparison.OrdinalIgnoreCase))
            {
                string? value = eq >= 0 ? arg[(eq + 1)..] : i + 1 < args.Length ? args[++i] : null;
                if (!PatcherSettings.TryParseGuidSeed(value, out int seed))
                {
                    Fail("--guid-seed requires an integer from 0 to 2147483647");
                    return [];
                }
                AppState.GuidSeed = seed;
                AppState.GuidSeedFromCommandLine = true;
                AppState.DeterministicGuid = AppState.DeterministicGuidFromCommandLine = true;
                continue;
            }
            if (option.Equals(SpriteAlphaToleranceOption, StringComparison.OrdinalIgnoreCase))
            {
                string? value = eq >= 0 ? arg[(eq + 1)..] : i + 1 < args.Length ? args[++i] : null;
                if (!PatcherSettings.TryParseSpriteAlphaTolerance(value, out byte tolerance))
                {
                    Fail($"{SpriteAlphaToleranceOption} requires an integer from 0 to {PatcherSettings.MaxSpriteAlphaTolerance}");
                    return [];
                }
                AppState.SpriteAlphaTolerance = tolerance;
                AppState.SpriteAlphaToleranceFromCommandLine = true;
                continue;
            }

            // 支持 --only=Value 这种写法
            if (eq > 0 && arg[..eq].Equals(OnlyOption, StringComparison.OrdinalIgnoreCase))
            {
                string value = arg[(eq + 1)..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    Fail($"{OnlyOption} requires a non-empty value");
                    return [];
                }
                AppState.CommandLineFilter = AppState.AssetFilter.Parse(value);
                Console.WriteLine($"[AssetFilter] --only '{value}'");
                continue;
            }

            // 支持 --preprocessor=Path 这种写法
            if (eq > 0 && arg[..eq].Equals(PreprocessorOption, StringComparison.OrdinalIgnoreCase))
            {
                AddPreprocessorPath(arg[(eq + 1)..]);
                continue;
            }

            remaining.Add(arg);
        }
        return remaining.ToArray();
    }

    private static void AddPreprocessorPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            Fail($"{PreprocessorOption} requires a non-empty path");
            return;
        }

        AppState.PreprocessorPaths.Add(path);
        AppState.PreprocessorsEnabled = true;
        AppState.PreprocessorsFromCommandLine = true;
        Console.WriteLine($"[Preprocessors] {PreprocessorOption}: '{path}'");
    }

    private static void Fail(string message)
    {
        Console.Error.WriteLine($"error: {message}");
        Console.Error.WriteLine();
        Console.Error.WriteLine(Usage);
        Environment.Exit(2);
    }
}
