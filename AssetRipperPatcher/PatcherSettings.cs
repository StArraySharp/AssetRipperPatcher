using System.Globalization;
using System.Text.Json;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;

namespace AssetRipperPatcher;

/// <summary>
/// Patcher-only settings that have no home in AssetRipper's <c>FullConfiguration</c>.
///
/// <para>AssetRipper's settings file is built from its own serialized types, so a
/// custom key written there would disappear on the next save. Patcher options live
/// in their own file beside it, written by the GUI and read at startup.</para>
/// </summary>
internal static class PatcherSettings
{
    private const string FileName = "AssetRipperPatcher.Settings.json";
    private const string ShaderAsmKey = "ShaderAsm";
    private const string SpriteAlphaToleranceKey = "SpriteAlphaTolerance";
    private const string PreprocessorsEnabledKey = "PreprocessorsEnabled";
    private const string DeterministicGuidKey = "DeterministicGuid";
    private const string RebuildAddressablesKey = "RebuildAddressables";
    private const string RemovePackagedDllsKey = "RemovePackagedDlls";
    private const string GuidSeedKey = "GuidSeed";
    public static bool TryParseGuidSeed(string? text, out int seed)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out seed);

    public const byte MaxSpriteAlphaTolerance = 254;

    public static bool TryParseSpriteAlphaTolerance(string? text, out byte value)
        => byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value <= MaxSpriteAlphaTolerance;

    public static string FilePath => Path.Join(LocalFileSystem.ExecutingDirectory, FileName);

    /// <summary>
    /// Load the persisted values into <see cref="AppState"/> unless a command-line
    /// flag already set the same switch; the explicit flag always wins.
    /// </summary>
    public static void LoadIntoAppState()
    {
        var (shaderAsm, spriteAlphaTolerance, preprocessorsEnabled, deterministicGuid, guidSeed, rebuildAddressables, removePackagedDlls) = Load();
        if (!AppState.RemovePackagedDllsFromCommandLine) AppState.RemovePackagedDlls = removePackagedDlls;
        if (!AppState.RebuildAddressablesFromCommandLine) AppState.RebuildAddressables = rebuildAddressables;
        if (!AppState.DeterministicGuidFromCommandLine) AppState.DeterministicGuid = deterministicGuid;
        if (!AppState.GuidSeedFromCommandLine) AppState.GuidSeed = guidSeed;
        if (!AppState.ShaderAsmFromCommandLine)
        {
            AppState.ShaderAsm = shaderAsm;
        }
        if (!AppState.SpriteAlphaToleranceFromCommandLine)
        {
            AppState.SpriteAlphaTolerance = spriteAlphaTolerance;
        }
        if (!AppState.PreprocessorsFromCommandLine)
        {
            AppState.PreprocessorsEnabled = preprocessorsEnabled;
        }
    }

    public static void Save()
    {
        try
        {
            string json = $$"""
                {
                  "{{RebuildAddressablesKey}}": {{(AppState.RebuildAddressables ? "true" : "false")}},
                  "{{RemovePackagedDllsKey}}": {{(AppState.RemovePackagedDlls ? "true" : "false")}},
                  "{{DeterministicGuidKey}}": {{(AppState.DeterministicGuid ? "true" : "false")}},
                  "{{GuidSeedKey}}": {{AppState.GuidSeed.ToString(CultureInfo.InvariantCulture)}},
                  "{{ShaderAsmKey}}": {{(AppState.ShaderAsm ? "true" : "false")}},
                  "{{SpriteAlphaToleranceKey}}": {{AppState.SpriteAlphaTolerance?.ToString(CultureInfo.InvariantCulture) ?? "null"}},
                  "{{PreprocessorsEnabledKey}}": {{(AppState.PreprocessorsEnabled ? "true" : "false")}}
                }
                """;
            File.WriteAllText(FilePath, json);
        }
        catch (Exception ex)
        {
            Logger.Warning(LogCategory.General, $"Failed to write patcher settings file: {ex.Message}");
        }
    }

    private static (bool ShaderAsm, byte? SpriteAlphaTolerance, bool PreprocessorsEnabled, bool DeterministicGuid,
        int GuidSeed, bool RebuildAddressables, bool RemovePackagedDlls) Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return (false, null, true, false, 0, true, false);
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(FilePath));
            JsonElement settings = document.RootElement;
            if (settings.ValueKind != JsonValueKind.Object)
            {
                return (false, null, true, false, 0, true, false);
            }

            bool shaderAsm = settings.TryGetProperty(ShaderAsmKey, out JsonElement shader)
                && shader.ValueKind == JsonValueKind.True;
            byte? spriteAlphaTolerance = null;
            if (settings.TryGetProperty(SpriteAlphaToleranceKey, out JsonElement alpha)
                && alpha.ValueKind != JsonValueKind.Null)
            {
                if (alpha.ValueKind == JsonValueKind.Number && alpha.TryGetByte(out byte value)
                    && value <= MaxSpriteAlphaTolerance)
                {
                    spriteAlphaTolerance = value;
                }
                else
                {
                    Logger.Warning(LogCategory.General, $"Ignoring invalid {SpriteAlphaToleranceKey}; expected an integer from 0 to {MaxSpriteAlphaTolerance}.");
                }
            }
            bool preprocessorsEnabled = !(settings.TryGetProperty(PreprocessorsEnabledKey, out JsonElement preprocessors)
                && preprocessors.ValueKind == JsonValueKind.False);
            bool deterministic = settings.TryGetProperty(DeterministicGuidKey, out var enabled)
                && enabled.ValueKind == JsonValueKind.True;
            int seed = 0;
            if (settings.TryGetProperty(GuidSeedKey, out var savedSeed) &&
                (savedSeed.ValueKind != JsonValueKind.Number || !savedSeed.TryGetInt32(out seed) || seed < 0))
            {
                seed = 0;
                Logger.Warning(LogCategory.General, "Invalid GuidSeed. Using 0.");
            }
            bool rebuild = !settings.TryGetProperty(RebuildAddressablesKey, out var savedRebuild)
                || savedRebuild.ValueKind != JsonValueKind.False;
            bool removePackagedDlls = settings.TryGetProperty(RemovePackagedDllsKey, out var savedRemoval)
                && savedRemoval.ValueKind == JsonValueKind.True;
            return (shaderAsm, spriteAlphaTolerance, preprocessorsEnabled, deterministic, seed, rebuild, removePackagedDlls);
        }
        catch (Exception ex)
        {
            Logger.Warning(LogCategory.General, $"Failed to read patcher settings file: {ex.Message}");
            return (false, null, true, false, 0, true, false);
        }
    }
}
