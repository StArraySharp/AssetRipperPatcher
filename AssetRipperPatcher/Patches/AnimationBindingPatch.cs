using AssetRipper.Assets;
using AssetRipper.Assets.Bundles;
using AssetRipper.Assets.Traversal;
using AssetRipper.Checksum;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Import.Logging;
using AssetRipper.Processing;
using AssetRipper.SourceGenerated.Classes.ClassID_4;
using AssetRipper.SourceGenerated.Classes.ClassID_74;
using AssetRipperPatcher.Patching;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AssetRipperPatcher.Patches;

internal static class AnimationBindingPatch
{
    private static readonly Regex Placeholder = new(@"^(path|script|missed|typetree)_0x([0-9A-Fa-f]{1,8})_");

    [PatchMethod(typeof(ExportHandler), nameof(ExportHandler.Process), PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.High)]
    public static void RestoreBindings(GameData gameData) => Repair(gameData.GameBundle);

    // AssetRipper's animator cache does not include every detached hierarchy.
    // Only collect candidate strings for unresolved keys. Reject collisions.
    internal static int Repair(GameBundle bundle)
    {
        Dictionary<(int Class, uint Hash), string?> candidates = [];
        List<((int Class, uint Hash) Key, Action<string> Set)> pending = [];
        var classes = new HashSet<int>();
        void Add(string name, int id)
        {
            if (!classes.Contains(id) || string.IsNullOrEmpty(name)) return;
            var key = (id, Crc32Algorithm.HashUTF8(name));
            if (!candidates.TryGetValue(key, out string? previous)) return;
            candidates[key] = previous == "" || previous == name ? name : null;
        }
        void Collect(string name, int id, Action<string> setter)
        {
            if (string.IsNullOrEmpty(name) || !name.Contains("_0x", StringComparison.Ordinal)) return;
            var match = Placeholder.Match(name);
            if (!match.Success || (match.Groups[1].Value == "path") != (id == -1)) return;
            uint key = uint.Parse(match.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            classes.Add(id);
            candidates.TryAdd((id, key), "");
            pending.Add(((id, key), setter));
        }

        foreach (var clip in bundle.FetchAssets().OfType<IAnimationClip>())
        {
            foreach (var c in clip.PositionCurves_C74) Collect(c.Path, -1, s => c.Path = s);
            foreach (var c in clip.RotationCurves_C74) Collect(c.Path, -1, s => c.Path = s);
            foreach (var c in clip.ScaleCurves_C74) Collect(c.Path, -1, s => c.Path = s);
            if (clip.Has_EulerCurves_C74())
                foreach (var c in clip.EulerCurves_C74) Collect(c.Path, -1, s => c.Path = s);
            foreach (var c in clip.FloatCurves_C74)
            {
                Collect(c.Path, -1, s => c.Path = s);
                Collect(c.Attribute, c.ClassID, s => c.Attribute = s);
            }
            if (clip.Has_PPtrCurves_C74())
            foreach (var c in clip.PPtrCurves_C74)
            {
                Collect(c.Path, -1, s => c.Path = s);
                Collect(c.Attribute, c.ClassID, s => c.Attribute = s);
            }
        }
        if (pending.Count == 0) return 0;

        HashSet<Type> inspected = [];
        foreach (var asset in bundle.FetchAssets())
        {
            if (classes.Contains(-1) && asset is ITransform transform)
            {
                // Any ancestor can be an animation root. Bound traversal for malformed parent cycles.
                string path = "";
                ITransform? node = transform;
                for (int i = 0; i < 256 && node?.GameObject_C4P is { } go; i++, node = node.Father_C4P)
                {
                    if (go.Name.IsEmpty) break;
                    path = path.Length == 0 ? go.Name.String : go.Name.String + "/" + path;
                    Add(path, -1);
                }
            }
            if (asset is IAnimationClip clip)
            {
                foreach (var c in clip.FloatCurves_C74)
                    if (!Placeholder.IsMatch(c.Attribute.String)) Add(c.Attribute, c.ClassID);
            }
            if (!classes.Contains(asset.ClassID) || (asset.ClassID != 114 && !inspected.Add(asset.GetType()))) continue;
            try { asset.WalkEditor(new FieldNames(name => Add(name, asset.ClassID))); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warning(LogCategory.Export, $"[Animation] Skipping {asset.PathID}: {ex.Message}");
            }
        }
        int repaired = 0;
        foreach (var (key, set) in pending)
            if (candidates[key] is { Length: > 0 } value) { set(value); repaired++; }
        Logger.Info(LogCategory.Export, $"[Animation] Resolved {repaired}/{pending.Count} missing bindings.");
        return repaired;
    }

    private sealed class FieldNames(Action<string> add) : AssetWalker
    {
        private readonly List<string> path = [];
        public override bool EnterField(IUnityAssetBase asset, string name)
        {
            if (path.Count >= 12) return false;
            path.Add(name);
            add(name);
            if (path.Count > 1) add(string.Join(".", path));
            return true;
        }
        public override void ExitField(IUnityAssetBase asset, string name) => path.RemoveAt(path.Count - 1);
        public override bool EnterList<T>(IReadOnlyList<T> list) => false;
    }
}
