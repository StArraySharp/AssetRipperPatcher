using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipperPatcher.Patches;

namespace AssetRipperPatcher.Addressables;

internal static partial class AddressableRebuild
{
    internal sealed record Entry(string Path, string Address, string Group, string[] Labels, string OriginalGuid);

    [GeneratedRegex(@"[_-][a-fA-F0-9]{32}$")]
    private static partial Regex HashSuffix();

    internal static IEnumerable<Entry> BuildEntries(AddressableCatalog catalog)
    {
        var byId = catalog.Locations.ToDictionary(l => l.Id);
        foreach (var location in catalog.Locations)
        {
            if (location.IsBundle || string.IsNullOrWhiteSpace(location.Address)) continue;
            var path = location.InternalId.Replace('\\', '/');
            var keys = location.Keys.Where(k => k.Type == "System.String").Select(k => k.Value).ToArray();
            string guid = keys.FirstOrDefault(k => Guid.TryParseExact(k, "N", out _)) ?? "";
            if (path.Split('/').Contains("..")) continue;
            if (!path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                if (guid.Length == 0) continue;
                path = "";
            }
            // Direct dependency order identifies the owning bundle. GetBundlePaths is
            // sorted and also contains transitive dependencies such as MonoScripts.
            string? bundle = location.Dependencies.Select(id => byId[id]).Where(l => l.IsBundle)
                .Select(l => l.InternalId).FirstOrDefault(p => !IsSharedBundle(p));
            string group = GroupName(bundle);
            string[] labels = keys.Where(k => !string.IsNullOrWhiteSpace(k) && k != location.Address
                && !Guid.TryParseExact(k, "N", out _) && !k.Contains('[') && !k.Contains(']'))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            yield return new(path, location.Address, group, labels, guid);
        }
    }

    private static bool IsSharedBundle(string path) =>
        path.Contains("_monoscripts", StringComparison.OrdinalIgnoreCase)
        || path.Contains("_unitybuiltin", StringComparison.OrdinalIgnoreCase);

    internal static string GroupName(string? bundle)
    {
        if (string.IsNullOrEmpty(bundle)) return "Recovered Addressables";
        string name = bundle.Split('?', '#')[0].Replace('\\', '/').Split('/')[^1];
        name = HashSuffix().Replace(Path.GetFileNameWithoutExtension(name), "");
        if (name.EndsWith("_all", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' or '.' ? c : '_').ToArray()).Trim(' ', '.');
        return name.Length is > 0 and <= 100 ? name : "Recovered Addressables";
    }

    internal static void Write(FileSystem files, string project, IEnumerable<Entry> entries, bool unity6)
    {
        var rows = entries.DistinctBy(e => (e.Path, e.Address, e.Group, string.Join("\0", e.Labels), e.OriginalGuid))
            .OrderBy(e => e.Group, StringComparer.Ordinal).ThenBy(e => e.Address, StringComparer.Ordinal).ToArray();
        if (rows.Length == 0) return;

        string folder = files.Path.Join(project, "Assets", "Editor", "AssetRipperAddressables");
        string manifest = files.Path.Join(project, "Packages", "manifest.json");
        if (unity6 && files.File.Exists(manifest) && JsonNode.Parse(files.File.ReadAllText(manifest)) is JsonObject root
            && root["dependencies"] is JsonObject packages && !packages.ContainsKey("com.unity.addressables")
            && UnityPackageCatalog.TryResolvePackage("Unity.Addressables", out var package))
        {
            packages[package.name] = UnityPackageCatalog.GetManifestVersion(package.version);
            files.File.WriteAllText(manifest, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        files.Directory.Create(folder);
        using Stream template = typeof(AddressableRebuild).Assembly.GetManifestResourceStream("AddressablesRebuilder.cs")
            ?? throw new IOException("Missing embedded Addressables editor script.");
        using StreamReader reader = new(template, Encoding.UTF8);
        WriteAsset("RebuildAddressables.cs", reader.ReadToEnd(), "MonoImporter");
        WriteAsset("entries.json", JsonSerializer.Serialize(new { entries = rows }, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        }), "TextScriptImporter");
        WriteAsset("AssetRipper.Addressables.Editor.asmdef", """
            {
                "name": "AssetRipper.Addressables.Editor",
                "references": ["Unity.Addressables.Editor", "Unity.Addressables", "Unity.ResourceManager"],
                "includePlatforms": ["Editor"],
                "overrideReferences": true,
                "autoReferenced": false,
                "defineConstraints": ["HAS_ADDRESSABLES"],
                "versionDefines": [{"name": "com.unity.addressables", "expression": "", "define": "HAS_ADDRESSABLES"}]
            }
            """, "AssemblyDefinitionImporter");
        Logger.Info(LogCategory.Export, $"[Addressables] Prepared {rows.Length} entries for Unity Editor group reconstruction.");

        void WriteAsset(string name, string content, string importer)
        {
            string path = files.Path.Join(folder, name);
            files.File.WriteAllText(path, content);
            if (files.File.Exists(path + ".meta")) return;
            var guid = DeterministicGuidPatch.Derive(AppState.DeterministicGuid ? AppState.GuidSeed : 0, "addressables-editor", name);
            files.File.WriteAllText(path + ".meta", $"fileFormatVersion: 2\nguid: {guid}\n{importer}:\n  externalObjects: {{}}\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n");
        }
    }
}
