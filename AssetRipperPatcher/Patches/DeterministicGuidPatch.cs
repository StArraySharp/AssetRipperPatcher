using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using AssetRipper.Assets;
using AssetRipper.Assets.Bundles;
using AssetRipper.Assets.Collections;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Project;
using AssetRipper.Export.UnityProjects.Scripts;
using AssetRipper.Import.Configuration;
using AssetRipper.Import.Logging;
using AssetRipper.Import.Structure.Assembly;
using AssetRipper.IO.Files;
using AssetRipper.Primitives;
using AssetRipper.SourceGenerated.Classes.ClassID_115;
using AssetRipperPatcher.Patching;

namespace AssetRipperPatcher.Patches;

internal static class DeterministicGuidPatch
{
    // Hash identities independently. A seeded PRNG stream would shift all IDs when the
    // filter, enumeration order or number of assets changes.
    internal static UnityGuid Derive(int seed, string kind, string key)
    {
        string input = FormattableString.Invariant($"AssetRipperPatcher/v1\0{seed}\0{kind}\0{key}");
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return UnityGuid.Parse(Convert.ToHexStringLower(digest.AsSpan(0, 16)));
    }

    [PatchMethod(typeof(ProjectExporter), "CreateCollections", Priority = HarmonyLib.Priority.High)]
    public static void AssignGuids(GameBundle fileCollection, ref List<IExportCollection> __result)
    {
        if (!AppState.DeterministicGuid) return;
        Logger.Info(LogCategory.Export, $"[GUID] Deterministic GUIDs enabled, seed {AppState.GuidSeed}.");
        Assign(__result, AppState.GuidSeed);
    }

    internal static void Assign(IEnumerable<IExportCollection> collections, int seed)
    {
        // AssetExportCollection<T> owns the generated GUID used by both ExportMeta and
        // CreateExportPointer. Set it before filtering/deduplication or serialization.
        var accessors = new Dictionary<Type, (PropertyInfo Asset, FieldInfo Guid)>();
        var seen = new HashSet<UnityGuid>();
        foreach (var collection in collections)
        {
            if (!collection.Exportable) continue;
            Type type = collection.GetType();
            if (!accessors.TryGetValue(type, out var fields))
            {
                Type? owner = type;
                while (owner != null && (!owner.IsGenericType || owner.GetGenericTypeDefinition() != typeof(AssetExportCollection<>)))
                    owner = owner.BaseType;
                if (owner == null) continue;
                fields = (owner.GetProperty("Asset")!, owner.GetField("<GUID>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingFieldException(owner.FullName, "GUID"));
                accessors.Add(type, fields);
            }
            IUnityObjectBase asset = collection is PrefabExportCollection prefab
                ? prefab.RootGameObject : (IUnityObjectBase)fields.Asset.GetValue(collection)!;
            var source = asset.Collection;
            string bundle = source.Bundle is ProcessedBundle ? "" : source.Bundle.Name;
            string key = FormattableString.Invariant($"{bundle}\0{source.Name}\0{asset.ClassID}\0{asset.PathID}");
            UnityGuid guid = Derive(seed, "asset", key);
            for (int n = 1; !seen.Add(guid); n++)
                guid = Derive(seed, "duplicate", FormattableString.Invariant($"{key}\0{n}"));
            fields.Guid.SetValue(collection, guid);
        }
    }

    [PatchMethod(typeof(SceneDefinition), nameof(SceneDefinition.FromName), PatchType = PatchType.Prefix)]
    public static void SceneName(string name, ref UnityGuid guid) => ScenePath("Assets/Scenes/" + name, ref guid);

    [PatchMethod(typeof(SceneDefinition), nameof(SceneDefinition.FromPath), PatchType = PatchType.Prefix)]
    public static void ScenePath(string path, ref UnityGuid guid)
    {
        if (AppState.DeterministicGuid && guid.IsZero)
            guid = Derive(AppState.GuidSeed, "scene", path.Replace('\\', '/'));
    }

    [PatchMethod(typeof(ScriptHashing), nameof(ScriptHashing.CalculateScriptGuid))]
    public static void ScriptGuid(IMonoScript script, ref UnityGuid __result)
    {
        if (AppState.DeterministicGuid)
            __result = Derive(AppState.GuidSeed, "script", $"{script.GetAssemblyNameFixed()}\0{script.Namespace}\0{script.ClassName_R}");
    }

    [PatchMethod(typeof(ProjectExporter), nameof(ProjectExporter.Export))]
    public static void AfterExport(GameBundle fileCollection, CoreConfiguration options, FileSystem fileSystem)
    {
        if (AppState.DeterministicGuid)
            CompleteScripts(options.ProjectRootPath, fileSystem, AppState.GuidSeed);
    }

    // ILSpy emits helper classes without a MonoScript. Unity would otherwise give
    // their files fresh GUIDs on first import. Keep all existing script importers.
    internal static void CompleteScripts(string project, FileSystem files, int seed)
    {
        foreach (string folder in new[] { "Scripts", "Plugins" })
        {
            string root = files.Path.Join(project, "Assets", folder);
            if (!files.Directory.Exists(root)) continue;
            foreach (string extension in new[] { "*.cs", "*.asmdef" })
            foreach (string path in files.Directory.EnumerateFiles(root, extension, SearchOption.AllDirectories))
            {
                if (files.File.Exists(path + ".meta")) continue;
                string relative = files.Path.GetRelativePath(project, path).Replace('\\', '/');
                UnityGuid guid = Derive(seed, "source", relative);
                string importer = extension == "*.cs" ? "MonoImporter" : "AssemblyDefinitionImporter";
                files.File.WriteAllText(path + ".meta", $"fileFormatVersion: 2\nguid: {guid}\n{importer}:\n  externalObjects: {{}}\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n");
            }
        }
    }
}
