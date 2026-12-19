using System.Text;
using System.Text.RegularExpressions;
using AssetRipper.Import.Logging;

namespace AssetRipperPatcher;

// Only edit the freshly generated tree. Unresolved or ambiguous candidates go in the report.
internal static class ReferenceRepair
{
    private static readonly Regex GuidField = new(@"(?m)^guid:[ \t]*([0-9a-fA-F]{32})\b");
    private static readonly Regex Created = new(@"(?m)^timeCreated: [0-9]+\b");
    private static readonly Regex MainObject = new(@"(?m)^  mainObjectFileID: (-?[0-9]+)\b");
    private static readonly Regex Header = new(@"(?m)^--- !u!(\d+) &(-?\d+)");
    private static readonly Regex Script = new(@"(?m)^  m_Script: (?<pointer>\{fileID: (-?\d+)(?:, guid: ([a-fA-F0-9]{32}), type: \d+)?\})");
    // Match Unity's inline PPtrs only in mapping values and list entries.
    // User strings can contain serialized examples, including full PPtrs.
    private static readonly Regex Pointer = new(@"(?m)^ *(?:- +)?(?:[\w.-]+: +)?(?<ptr>\{fileID: (-?\d+)(?:, guid: ([0-9a-fA-F]{32}), type: \d+)?\})[ \t]*\r?$");
    private static readonly Regex Field = new(@"(?m)^  ([\w]+):");
    private static readonly HashSet<string> Common = ["m_ObjectHideFlags", "m_CorrespondingSourceObject",
        "m_PrefabInstance", "m_PrefabAsset", "m_GameObject", "m_Enabled", "m_EditorHideFlags", "m_Script",
        "m_Name", "m_EditorClassIdentifier", "m_PrefabParentObject", "m_PrefabInternal"];
    private sealed record Issue(string File, string Object, string Problem, string Reference, string? Replacement);

    private static string? ReadGuid(string path)
    {
        if (!File.Exists(path)) return null;
        foreach (var line in File.ReadLines(path).Take(8))
            if (line.StartsWith("guid:", StringComparison.Ordinal) && GuidField.Match(line) is { Success: true } match)
                return match.Groups[1].Value;
        return null;
    }

    private static string? Signature(string doc)
    {
        var fields = Field.Matches(doc).Select(m => m.Groups[1].Value).Where(n => !Common.Contains(n)).Distinct().Order(StringComparer.Ordinal).ToArray();
        return fields.Length < 3 ? null : string.Join("|", fields);
    }

    private static bool IsYaml(string file)
    {
        using var stream = File.OpenRead(file);
        Span<byte> start = stackalloc byte[8];
        int n = stream.Read(start);
        return start[..n].StartsWith("%YAML"u8) || start[..n].StartsWith("\uFEFF%YAML"u8);
    }

    internal static void Run(string root, string? previous, bool repair)
    {
        string project = Path.Join(root, "ExportedProject");
        if (!Directory.Exists(project)) return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var files = Directory.GetFiles(project, "*", options);
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var issues = new List<Issue>();
        var signatures = new Dictionary<string, string?>();
        var ids = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var mainIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var documents = new List<string>();
        var packageScripts = UnityPackageCatalog.AllPackages.SelectMany(p => p.asmdefs).SelectMany(a => a.types)
            .Where(t => !t.guid.IsZero).Select(t => t.guid.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var meta in files.Where(f => f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)))
        {
            if (ReadGuid(meta) is not { } guid) continue;
            if (previous != null)
            {
                string dest = Path.Join(previous, Path.GetRelativePath(root, meta));
                ProjectOutput.CheckDestination(previous, dest);
                if (ReadGuid(dest) is { } existing)
                {
                    // Exporters generate a fresh timestamp on every run. Preserve the
                    // original creation time even when the GUID is already stable.
                    string? created = File.ReadLines(dest).Take(8).FirstOrDefault(Created.IsMatch);
                    if (created != null)
                    {
                        string before = File.ReadAllText(meta);
                        string after = Created.Replace(before, created, 1);
                        if (before != after) File.WriteAllText(meta, after);
                    }
                    if (existing != guid)
                    {
                        if (remap.TryGetValue(guid, out var other) && other != existing)
                            throw new InvalidDataException($"Ambiguous GUID mapping for {guid}");
                        remap[guid] = existing;
                        guid = existing;
                    }
                }
            }
            if (File.Exists(meta[..^5]) || Directory.Exists(meta[..^5])) known[guid] = meta[..^5];
        }

        // Serialized YAML may contain a very large hex texture payload. Scan one file at a time.
        foreach (string file in files)
        {
            bool meta = file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
            if (meta && remap.Count == 0) continue;
            if (!meta && !IsYaml(file)) continue;
            if (!repair && remap.Count == 0) continue;
            string text = File.ReadAllText(file);
            if (remap.Count > 0)
            {
                string replaced = meta ? GuidField.Replace(text, m => remap.TryGetValue(m.Groups[1].Value, out var replacement)
                    ? m.Value[..^32] + replacement : m.Value, 1) : text;
                replaced = Pointer.Replace(replaced, m => m.Groups[2].Success && remap.TryGetValue(m.Groups[2].Value, out var mapped)
                    ? m.Value.Replace(m.Groups[2].Value, mapped, StringComparison.Ordinal) : m.Value);
                if (replaced != text) File.WriteAllText(file, text = replaced);
            }
            if (meta || !repair) continue;
            var headers = Header.Matches(text);
            if (ReadGuid(file + ".meta") is { } id)
            {
                ids[id] = headers.Select(h => h.Groups[2].Value).ToHashSet();
                if (headers.Count == 1 && File.ReadLines(file + ".meta").Take(24)
                    .Any(line => MainObject.Match(line) is { Success: true } main && main.Groups[1].Value == headers[0].Groups[2].Value))
                    mainIds[id] = headers[0].Groups[1].Value + "00000";
            }
            if (!text.Contains("{fileID:", StringComparison.Ordinal)) continue;
            documents.Add(file);
            for (int i = 0; i < headers.Count; i++)
            {
                if (headers[i].Groups[1].Value != "114") continue;
                string doc = text[headers[i].Index..(i + 1 == headers.Count ? text.Length : headers[i + 1].Index)];
                Match script = Script.Match(doc);
                if (!script.Success || script.Groups[1].Value != "11500000") continue;
                string guid = script.Groups[2].Value;
                if (!IsScript(guid) || Signature(doc) is not { } signature) continue;
                if (!signatures.TryAdd(signature, guid) && signatures[signature] != guid) signatures[signature] = null;
            }
        }

        bool IsScript(string guid) => packageScripts.Contains(guid) ||
            known.TryGetValue(guid, out var file) && file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        int fixedCount = 0;
        int fixedIds = 0;
        foreach (var file in documents)
        {
            string relative = Path.GetRelativePath(project, file);
            string text = File.ReadAllText(file);
            var headers = Header.Matches(text);
            var local = headers.Select(h => h.Groups[2].Value).ToHashSet();
            var edits = new List<(int Start, int Length, string Value)>();
            int index = 0;
            foreach (Match match in Pointer.Matches(text))
            {
                var ptr = match.Groups["ptr"];
                while (index + 1 < headers.Count && headers[index + 1].Index <= ptr.Index) index++;
                if (headers.Count == 0) continue;
                string owner = headers[index].Groups[2].Value;
                string fileId = match.Groups[1].Value;
                string guid = match.Groups[2].Value;
                bool script = headers[index].Groups[1].Value == "114" && text.AsSpan(0, ptr.Index).EndsWith("\n  m_Script: ");
                if (guid.StartsWith("0000000000000000", StringComparison.Ordinal) && guid.Trim('0').Length != 0) continue;
                if (script)
                {
                    if (IsScript(guid) && fileId == "11500000") continue;
                    if (known.TryGetValue(guid, out var asset) && asset.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    string doc = text[headers[index].Index..(index + 1 == headers.Count ? text.Length : headers[index + 1].Index)];
                    string? replacement = IsScript(guid) ? guid :
                        Signature(doc) is { } sig ? signatures.GetValueOrDefault(sig) : null;
                    string? value = replacement == null ? null : $"{{fileID: 11500000, guid: {replacement}, type: 3}}";
                    if (value != null)
                    {
                        edits.Add((ptr.Index, ptr.Length, value));
                        fixedCount++;
                    }
                    issues.Add(new(relative, owner, "script", ptr.Value, value));
                }
                else if (fileId != "0")
                {
                    if (guid.Length == 0 ? !local.Contains(fileId) :
                        ids.TryGetValue(guid, out var objects) ? !objects.Contains(fileId) :
                        !known.ContainsKey(guid) && !packageScripts.Contains(guid))
                    {
                        // Only redirect a stale Unity default ID for the same class to a
                        // single, explicitly declared main object. Never guess sub-assets.
                        string? value = null;
                        if (mainIds.TryGetValue(guid, out string? canonical) && canonical == fileId)
                        {
                            value = ptr.Value.Replace("fileID: " + fileId, "fileID: " + ids[guid].Single());
                            edits.Add((ptr.Index, ptr.Length, value));
                            fixedIds++;
                        }
                        issues.Add(new(relative, owner, guid.Length != 0 && !known.ContainsKey(guid) ? "guid" : "fileID", ptr.Value, value));
                    }
                }
            }
            if (edits.Count == 0) continue;
            var result = new StringBuilder(text);
            foreach (var edit in edits.AsEnumerable().Reverse()) result.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Value);
            File.WriteAllText(file, result.ToString());
        }
        ProjectOutput.SaveJson(Path.Join(root, "ARP-References.json"), new { RemappedGuids = remap.Count, RepairedScripts = fixedCount, RepairedFileIds = fixedIds, Issues = issues });
        Logger.Info(LogCategory.Export, $"[References] {remap.Count} GUID mappings, {fixedCount} scripts and {fixedIds} fileIDs repaired, {issues.Count - fixedCount - fixedIds} unresolved.");
    }
}
