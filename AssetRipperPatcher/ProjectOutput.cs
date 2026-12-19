using System.Security.Cryptography;
using System.Text.Json;
using AssetRipper.Import.Logging;
using AssetRipper.GUI.Web;

namespace AssetRipperPatcher;

internal static class ProjectOutput
{
    internal const string Manifest = ".arp-files.json";
    internal static void ExportLoaded(string path)
    {
        // The upstream method also returns normally when deletion was declined.
        // ExportHandler sets ExportRootPath only when the export actually starts.
        string previous = GameFileLoader.Settings.ExportRootPath;
        try
        {
            GameFileLoader.Settings.ExportRootPath = "";
            GameFileLoader.ExportUnityProject(path).GetAwaiter().GetResult();
            if (GameFileLoader.Settings.ExportRootPath != path)
                throw new OperationCanceledException("Export cancelled.");
        }
        finally { GameFileLoader.Settings.ExportRootPath = previous; }
    }
    internal sealed record Summary(int Written, int Unchanged, List<string> Protected);
    private static readonly EnumerationOptions Files = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
    };

    internal static void Run(string output, bool incremental, bool repair, Action<string> export)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        if (Path.GetDirectoryName(target) is null || Path.GetFileName(target) is "Desktop" or "Downloads" or "Documents")
            throw new IOException($"Invalid export directory: {target}");
        bool previous = AppState.DeterministicGuid;
        string? stage = null;
        try
        {
            if (incremental)
            {
                AppState.DeterministicGuid = true;
                string parent = Path.GetDirectoryName(target)!;
                Directory.CreateDirectory(parent);
                stage = Path.Join(parent, ".arp-stage-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
            }
            string root = stage ?? target;
            export(root);
            if (!Directory.Exists(Path.Join(root, "ExportedProject")))
                throw new IOException("No project was exported.");
            if (repair || incremental) ReferenceRepair.Run(root, stage is null ? null : target, repair);
            var result = Merge(root, target, Patches.AssetTypeFilterPatch.IsTargeted);
            Logger.Info(LogCategory.Export, $"[Incremental] Written {result.Written}, unchanged {result.Unchanged}, protected {result.Protected.Count}.");
            if (result.Protected.Count > 0)
                Logger.Warning(LogCategory.Export, $"[Incremental] Kept local changes: {string.Join(", ", result.Protected.Take(8))}");
        }
        finally
        {
            AppState.DeterministicGuid = previous;
            if (stage != null && Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // Only the staged export supplies paths. A manifest never authorizes deleting files.
    internal static Summary Merge(string source, string target, bool partial = false)
    {
        bool fresh = source == target;
        Directory.CreateDirectory(target);
        string manifest = Path.Join(target, Manifest);
        CheckDestination(target, manifest);
        var known = !fresh && File.Exists(manifest)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(manifest))
                ?? throw new InvalidDataException(Manifest)
            : new Dictionary<string, string>();
        int written = 0, same = 0;
        List<string> conflicts = [];
        foreach (var file in Directory.EnumerateFiles(source, "*", Files))
        {
            string key = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (key is Manifest or ".arp-conflicts.json") continue;
            string dest = Path.Join(target, key);
            // A filtered update must not replace a full project's package manifest,
            // version, settings or global path index with the subset's data.
            if (partial && File.Exists(dest) && !key.StartsWith("ExportedProject/Assets/", StringComparison.Ordinal)
                && key != "ARP-References.json") continue;
            string hash = Digest(file);
            if (!fresh)
            {
                CheckDestination(target, dest);
                if (File.Exists(dest))
                {
                    string current = Digest(dest);
                    if (current == hash)
                    {
                        same++;
                        known[key] = hash;
                        continue;
                    }
                    if (!known.TryGetValue(key, out string? old) || current != old)
                    {
                        conflicts.Add(key);
                        continue;
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                // The staging directory is adjacent to the destination on the same volume.
                File.Move(file, dest, overwrite: true);
            }
            known[key] = hash;
            written++;
        }
        SaveJson(manifest, known);
        SaveJson(Path.Join(target, ".arp-conflicts.json"), conflicts);
        return new(written, same, conflicts);
    }

    internal static void CheckDestination(string target, string path)
    {
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            if ((Directory.Exists(p) || File.Exists(p)) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Linked destination is not supported: {p}");
            if (p == target) return;
        }
        throw new IOException($"Invalid export destination: {path}");
    }

    internal static void SaveJson<T>(string path, T data)
    {
        string json = JsonSerializer.Serialize(data);
        if (File.Exists(path) && File.ReadAllText(path) == json) return;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, true);
    }
}
