using AssetRipper.Export.Configuration;
using AssetRipper.GUI.Web;
using AssetRipper.Import.Configuration;
using AssetRipper.Processing.Configuration;
using System.Globalization;

namespace AssetRipperPatcher.Api;

/// <summary>
/// 设置页的数据源。
///
/// <para><b>为什么手写清单而不是走源生成器。</b>AssetRipper 的 SettingsPage.g.cs 由
/// 源生成器从 Razor 式页面生成，只产出 HTML 片段。这里用「键 → 反射 setter」的显式清单，
/// 前端拿到的是结构化 schema，可以直接渲染成 Fluent 控件，并且带上每个选项的说明。</para>
///
/// <para><b>说明文案从哪来。</b>与原始 WebUI 一一对应：<c>DropDownSetting&lt;T&gt;</c> 子类
/// 里的 <c>GetDisplayName</c>/<c>GetDescription</c>，以及 <c>Localizations/*.json</c> 的原文。
/// 这里把它们收进 <see cref="LocalizedText"/> 的 <c>opt.*</c> / <c>desc.*</c> 前缀下。</para>
/// </summary>
internal static class SettingsService
{
	private static FullConfiguration Configuration => GameFileLoader.Settings;

	public static SettingsDto Get()
	{
		ImportSettings import = Configuration.ImportSettings;
		ProcessingSettings processing = Configuration.ProcessingSettings;
		ExportSettings export = Configuration.ExportSettings;

		return new SettingsDto(
			// 与上游一致：导入资源后设置锁定，避免导出中途改配置导致不一致。
			ReadOnly: GameFileLoader.IsLoaded,
			Groups:
			[
				new SettingGroupDto("import",
				[
					Enum<ScriptContentLevel>("Import.ScriptContentLevel", import.ScriptContentLevel),
					Enum<StreamingAssetsMode>("Import.StreamingAssetsMode", import.StreamingAssetsMode),
					Text("Import.DefaultVersion", import.DefaultVersion.ToString()),
					Text("Import.TargetVersion", import.TargetVersion.ToString()),
					Bool("Import.EnablePreprocessors", AppState.PreprocessorsEnabled),
					Bool("Processing.EnablePrefabOutlining", processing.EnablePrefabOutlining),
					Bool("Processing.EnableStaticMeshSeparation", processing.EnableStaticMeshSeparation),
					Enum<BundledAssetsExportMode>("Processing.BundledAssetsExportMode", processing.BundledAssetsExportMode),
				]),
				new SettingGroupDto("export",
				[
					Enum<AudioExportFormat>("Export.AudioExportFormat", export.AudioExportFormat),
					Enum<ImageExportFormat>("Export.ImageExportFormat", export.ImageExportFormat),
					Enum<LightmapTextureExportFormat>("Export.LightmapTextureExportFormat", export.LightmapTextureExportFormat),
					Enum<SpriteExportMode>("Export.SpriteExportMode", export.SpriteExportMode),
					Number("Export.SpriteAlphaTolerance", AppState.SpriteAlphaTolerance, 0, PatcherSettings.MaxSpriteAlphaTolerance),
					Enum<ShaderExportMode>("Export.ShaderExportMode", export.ShaderExportMode),
					Bool("Export.RebuildAddressables", AppState.RebuildAddressables),
					Bool("Export.RemovePackagedDlls", AppState.RemovePackagedDlls),
					Bool("Export.DeterministicGuid", AppState.DeterministicGuid),
					Number("Export.GuidSeed", AppState.GuidSeed, 0, int.MaxValue),
					Bool("Export.ShaderAsm", AppState.ShaderAsm),
					Enum<TextExportMode>("Export.TextExportMode", export.TextExportMode),
										Enum<ScriptExportMode>("Export.ScriptExportMode", export.ScriptExportMode),
					Enum<ScriptLanguageVersion>("Export.ScriptLanguageVersion", export.ScriptLanguageVersion),
					Bool("Export.ScriptTypesFullyQualified", export.ScriptTypesFullyQualified),
					Bool("Export.PreferOriginalTextureExtension", export.PreferOriginalTextureExtension),
					Bool("Export.ExportUnreadableAssets", export.ExportUnreadableAssets),
					Bool("Export.SaveSettingsToDisk", export.SaveSettingsToDisk),
				]),
				new SettingGroupDto("processing",
				[
					Bool("Processing.RemoveNullableAttributes", processing.RemoveNullableAttributes),
					Bool("Processing.PublicizeAssemblies", processing.PublicizeAssemblies),
				]),
				new SettingGroupDto("experimental",
				[
					Bool("Processing.EnableAssetDeduplication", processing.EnableAssetDeduplication),
				]),
			]);
	}

	/// <summary>设置项标题。</summary>
	private static string Label(string key) => LocalizedText.Get($"setting.{key}");

	/// <summary>设置项自身的说明（不是选项说明）。没有则为 null。</summary>
	private static string? Description(string key) => TryGetText($"setting.{key}.desc");

	private static SettingDto Bool(string key, bool value)
		=> new(key, Label(key), Description(key), "bool", value ? "true" : "false", null);

	private static SettingDto Text(string key, string value)
		=> new(key, Label(key), Description(key), "text", value, null);

	private static SettingDto Number(string key, int? value, int min, int max)
		=> new(key, Label(key), Description(key), "number", value?.ToString(CultureInfo.InvariantCulture), null, min, max);

	/// <summary>
	/// 枚举项。每个选项都带显示名和说明，前端在选择后立即显示对应说明 ——
	/// 这正是原始 WebUI 里 <c>option-description</c> 那段的效果。
	/// </summary>
	private static SettingDto Enum<TEnum>(string key, TEnum value) where TEnum : struct, System.Enum
	{
		string shortName = typeof(TEnum).Name;
		List<SettingOptionDto> options = new();
		foreach (TEnum item in System.Enum.GetValues<TEnum>())
		{
			string name = item.ToString();
			options.Add(new SettingOptionDto(
				Value: name,
				Label: TryGetText($"opt.{shortName}.{name}") ?? name,
				Description: OptionDescription(key, shortName, name)));
		}

		return new SettingDto(key, Label(key), Description(key), "enum", value.ToString(), options);
	}

	/// <summary>缺键时返回 null，这样前端可以区分「没有说明」和「说明是空串」。</summary>
	private static string? TryGetText(string key)
	{
		string text = LocalizedText.Get(key);
		// LocalizedText.Get 在两种语言都缺键时返回键本身，据此判断。
		return text.StartsWith("opt.", StringComparison.Ordinal) || text.StartsWith("desc.", StringComparison.Ordinal)
			|| text.StartsWith("setting.", StringComparison.Ordinal)
			? null
			: text;
	}

	private static string? OptionDescription(string settingKey, string shortName, string valueName)
	{
		// 优先按「设置项」的键找（图片/光照贴图这类整组共用一段说明），
		// 再退回按「枚举类型 + 值」的键找。
		return TryGetText($"desc.{settingKey}") ?? TryGetText($"desc.{shortName}.{valueName}");
	}

	/// <summary>设置是否因「已导入资源」而不可修改。</summary>
	public static bool IsLocked => GameFileLoader.IsLoaded;

	/// <summary>应用一批键值改动。返回 null 表示成功，否则是错误说明。</summary>
	public static string? Update(IReadOnlyDictionary<string, string?> values)
	{
		if (IsLocked)
		{
			return LocalizedText.Get("settings.locked");
		}

		List<Action> changes = new(values.Count);
		foreach ((string key, string? value) in values)
		{
			string? error = PrepareChange(key, value, changes);
			if (error is not null)
			{
				return error;
			}
		}

		foreach (Action change in changes)
		{
			change();
		}
		Configuration.MaybeSaveToDefaultPath();
		if (Configuration.SaveSettingsToDisk)
		{
			PatcherSettings.Save();
		}
		return null;
	}

	private static string? PrepareChange(string key, string? value, List<Action> changes)
	{
		ImportSettings import = Configuration.ImportSettings;
		ProcessingSettings processing = Configuration.ProcessingSettings;
		ExportSettings export = Configuration.ExportSettings;

		void Set<T>(T parsed, Action<T> setter) => changes.Add(() => setter(parsed));

		try
		{
			switch (key)
			{
				case "Import.ScriptContentLevel": Set(Parse<ScriptContentLevel>(value), v => import.ScriptContentLevel = v); break;
				case "Import.StreamingAssetsMode": Set(Parse<StreamingAssetsMode>(value), v => import.StreamingAssetsMode = v); break;
				case "Import.DefaultVersion": Set(AssetRipper.Primitives.UnityVersion.Parse(value ?? ""), v => import.DefaultVersion = v); break;
				case "Import.TargetVersion": Set(AssetRipper.Primitives.UnityVersion.Parse(value ?? ""), v => import.TargetVersion = v); break;
				case "Import.EnablePreprocessors": Set(ParseBool(value), v => AppState.PreprocessorsEnabled = v); break;

				case "Processing.EnablePrefabOutlining": Set(ParseBool(value), v => processing.EnablePrefabOutlining = v); break;
				case "Processing.EnableStaticMeshSeparation": Set(ParseBool(value), v => processing.EnableStaticMeshSeparation = v); break;
				case "Processing.EnableAssetDeduplication": Set(ParseBool(value), v => processing.EnableAssetDeduplication = v); break;
				case "Processing.RemoveNullableAttributes": Set(ParseBool(value), v => processing.RemoveNullableAttributes = v); break;
				case "Processing.PublicizeAssemblies": Set(ParseBool(value), v => processing.PublicizeAssemblies = v); break;
				case "Processing.BundledAssetsExportMode": Set(Parse<BundledAssetsExportMode>(value), v => processing.BundledAssetsExportMode = v); break;

				case "Export.AudioExportFormat": Set(Parse<AudioExportFormat>(value), v => export.AudioExportFormat = v); break;
				case "Export.ImageExportFormat": Set(Parse<ImageExportFormat>(value), v => export.ImageExportFormat = v); break;
				case "Export.LightmapTextureExportFormat": Set(Parse<LightmapTextureExportFormat>(value), v => export.LightmapTextureExportFormat = v); break;
				case "Export.ScriptExportMode": Set(Parse<ScriptExportMode>(value), v => export.ScriptExportMode = v); break;
				case "Export.ScriptLanguageVersion": Set(Parse<ScriptLanguageVersion>(value), v => export.ScriptLanguageVersion = v); break;
				case "Export.ScriptTypesFullyQualified": Set(ParseBool(value), v => export.ScriptTypesFullyQualified = v); break;
				case "Export.ShaderExportMode": Set(Parse<ShaderExportMode>(value), v => export.ShaderExportMode = v); break;
				case "Export.RebuildAddressables": Set(ParseBool(value), v => AppState.RebuildAddressables = v); break;
				case "Export.RemovePackagedDlls": Set(ParseBool(value), v => AppState.RemovePackagedDlls = v); break;
				case "Export.DeterministicGuid": Set(ParseBool(value), v => AppState.DeterministicGuid = v); break;
				case "Export.GuidSeed":
					if (!PatcherSettings.TryParseGuidSeed(value, out int seed))
						return LocalizedText.Get("settings.guidSeed.invalid");
					Set(seed, v => AppState.GuidSeed = v);
					break;
				case "Export.ShaderAsm": Set(ParseBool(value), v => AppState.ShaderAsm = v); break;
				case "Export.SpriteExportMode": Set(Parse<SpriteExportMode>(value), v => export.SpriteExportMode = v); break;
				case "Export.SpriteAlphaTolerance": Set(ParseAlphaTolerance(value), v => AppState.SpriteAlphaTolerance = v); break;
				case "Export.TextExportMode": Set(Parse<TextExportMode>(value), v => export.TextExportMode = v); break;
				case "Export.ExportUnreadableAssets": Set(ParseBool(value), v => export.ExportUnreadableAssets = v); break;
				case "Export.PreferOriginalTextureExtension": Set(ParseBool(value), v => export.PreferOriginalTextureExtension = v); break;
				case "Export.SaveSettingsToDisk": Set(ParseBool(value), v => export.SaveSettingsToDisk = v); break;

				default:
					return $"Unknown setting: {key}";
			}
		}
		catch (Exception ex)
		{
			return $"{key}: '{value}' → {ex.Message}";
		}

		return null;

		static byte? ParseAlphaTolerance(string? value)
		{
			if (string.IsNullOrEmpty(value))
			{
				return null;
			}
			return PatcherSettings.TryParseSpriteAlphaTolerance(value, out byte parsed)
				? parsed
				: throw new FormatException(LocalizedText.Get("settings.spriteAlphaTolerance.invalid"));
		}

		static TEnum Parse<TEnum>(string? value) where TEnum : struct, System.Enum
			=> System.Enum.TryParse(value, ignoreCase: true, out TEnum parsed) && System.Enum.IsDefined(parsed)
				? parsed
				: throw new FormatException($"not a valid {typeof(TEnum).Name}");

		static bool ParseBool(string? value)
			=> bool.TryParse(value, out bool parsed) ? parsed : throw new FormatException("not a valid boolean");
	}
}
