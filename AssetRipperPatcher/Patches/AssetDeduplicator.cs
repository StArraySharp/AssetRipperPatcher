using System.Buffers;
using System.Security.Cryptography;
using AssetRipper.Assets;
using AssetRipper.Assets.Collections;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Audio;
using AssetRipper.Export.UnityProjects.Miscellaneous;
using AssetRipper.Export.UnityProjects.Textures;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.IO.Files.ResourceFiles;
using AssetRipper.IO.Files.SerializedFiles;
using AssetRipper.Primitives;
using AssetRipper.Processing.Textures;
using AssetRipper.SourceGenerated.Classes.ClassID_213;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipper.SourceGenerated.Subclasses.StreamedResource;
using AssetRipper.SourceGenerated.Subclasses.StreamingInfo;

namespace AssetRipperPatcher.Patches;

internal static class AssetDeduplicator
{
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        "Texture2D", "Texture2DArray", "Texture3D", "Cubemap", "CubemapArray",
        "Mesh", "AudioClip", "Shader", "Material", "TextAsset", "Font",
        "AnimationClip", "AnimatorController", "PhysicMaterial", "PhysicsMaterial", "PhysicsMaterial2D",
    };

    private sealed record Candidate(int Index, IUnityObjectBase[] Assets, int[] References)
    {
        public Candidate? Canonical { get; set; }
    }

    private readonly record struct ContentKey(Type CollectionType, IAssetExporter Exporter, string Fingerprint);
    private readonly record struct Shape(Type CollectionType, IAssetExporter Exporter, int ClassId, string Name, int AssetCount);

    internal static void Merge(List<IExportCollection> collections)
    {
        var assets = new Dictionary<IUnityObjectBase, int>(ReferenceEqualityComparer.Instance);
        AddKnownRedirects(collections, assets);
        var payloads = new Dictionary<(ResourceFile File, ulong Offset, ulong Size), string>();
        var candidates = new Dictionary<ContentKey, List<Candidate>>();
        var inputs = new List<(int Index, ExportCollection Collection, IUnityObjectBase[] Members)>();
        for (int i = 0; i < collections.Count; i++)
        {
            if (collections[i] is not ExportCollection collection || !collections[i].Exportable)
            {
                continue;
            }
            IUnityObjectBase[] members = collection is TextureExportCollection or FontAssetExportCollection
                ? collection.Assets.ToArray()
                : collection.Assets.Take(2).ToArray();
            if (CanMerge(collection, members))
            {
                inputs.Add((i, collection, members));
            }
        }

        // Avoid reading payloads for assets whose names or collection layouts have no match.
        var comparable = inputs.GroupBy(input => new Shape(input.Collection.GetType(), input.Collection.AssetExporter,
            input.Members[0].ClassID, input.Members[0].GetBestName(), input.Members.Length))
            .Where(group => group.Skip(1).Any()).SelectMany(group => group);
        foreach (var (index, collection, members) in comparable)
        {
            (string Digest, int[] References)? fingerprint;
            try
            {
                fingerprint = Fingerprint(collection, members, assets, payloads);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException)
            {
                Logger.Warning(LogCategory.Export, $"[Dedup] '{collection.Name}': {ex.Message}");
                continue;
            }

            if (fingerprint is not { } value)
            {
                continue;
            }
            var key = new ContentKey(collection.GetType(), collection.AssetExporter, value.Digest);
            if (!candidates.TryGetValue(key, out List<Candidate>? group))
            {
                candidates.Add(key, group = []);
            }
            group.Add(new(index, members, value.References));
        }

        List<Candidate>[] groups = candidates.Values.Where(group => group.Count > 1).ToArray();
        Dictionary<int, int> aliases = new();
        List<Candidate> duplicates = [];
        List<Candidate> pending = [];
        do
        {
            pending.Clear();
            foreach (List<Candidate> group in groups)
            {
                var canonicalByReference = new Dictionary<int[], Candidate>(ReferenceComparer.Instance);
                foreach (Candidate candidate in group)
                {
                    if (candidate.Canonical is not null)
                    {
                        continue;
                    }

                    // Normalize only against proven aliases from previous passes. Distinct,
                    // cyclic dependencies cannot make each other appear equivalent.
                    int[] references = aliases.Count == 0 ? candidate.References
                        : Array.ConvertAll(candidate.References, id => ResolveAlias(aliases, id));
                    if (canonicalByReference.TryGetValue(references, out Candidate? canonical))
                    {
                        candidate.Canonical = canonical;
                        pending.Add(candidate);
                    }
                    else
                    {
                        canonicalByReference.Add(references, candidate);
                    }
                }
            }

            foreach (Candidate duplicate in pending)
            {
                for (int i = 0; i < duplicate.Assets.Length; i++)
                {
                    int original = GetAssetId(assets, duplicate.Assets[i]);
                    int target = GetAssetId(assets, duplicate.Canonical!.Assets[i]);
                    aliases.Add(original, target);
                }
            }
            duplicates.AddRange(pending);
        }
        while (pending.Count != 0);

        HashSet<int> retainedCollections = [];
        foreach (Candidate duplicate in duplicates)
        {
            Candidate canonical = duplicate.Canonical!;
            while (canonical.Canonical is { } next)
            {
                canonical = next;
            }
            retainedCollections.Add(canonical.Index);
            collections[duplicate.Index] = new DeduplicatedCollection(collections[duplicate.Index],
                duplicate.Assets, canonical.Assets);
        }

        Logger.Info(LogCategory.Export,
            $"[Dedup] Merged {duplicates.Count} duplicate collection(s) into {retainedCollections.Count} canonical collection(s).");
    }

    private static void AddKnownRedirects(IEnumerable<IExportCollection> collections, Dictionary<IUnityObjectBase, int> assets)
    {
        Dictionary<MetaPtr, int> ids = [];
        foreach (IExportCollection collection in collections)
        {
            switch (collection)
            {
                case SingleRedirectExportCollection single:
                    Add(single.Asset, single.Pointer);
                    break;
                case RedirectExportCollection redirect:
                    foreach (IUnityObjectBase asset in redirect.Assets)
                    {
                        // RedirectExportCollection has a fixed target and does not consult the container.
                        Add(asset, redirect.CreateExportPointer(container: null!, asset, isLocal: false));
                    }
                    break;
            }
        }

        void Add(IUnityObjectBase asset, MetaPtr pointer)
        {
            if (pointer.FileID == 0 || pointer.GUID.IsZero || pointer.GUID == UnityGuid.MissingReference)
            {
                return;
            }
            if (!ids.TryGetValue(pointer, out int id))
            {
                id = GetAssetId(assets, asset);
                ids.Add(pointer, id);
            }
            else
            {
                assets.TryAdd(asset, id);
            }
        }
    }

    private static bool CanMerge(ExportCollection collection, IUnityObjectBase[] assets)
    {
        if (assets.Length == 1)
        {
            return SupportedTypes.Contains(assets[0].ClassName);
        }

        // The font importer owns the generated material and texture fileIDs.
        if (collection is FontAssetExportCollection)
        {
            return true;
        }

        // Native texture export owns both the imported texture and the Sprite fileIDs.
        // Keep atlas-backed groups and groups split by the YAML Sprite exporter intact.
        return collection is TextureExportCollection texture
            && texture.Asset.MainAsset is SpriteInformationObject info
            && assets.Length == info.Sprites.Count + 2
            && assets.All(asset => asset == texture.Asset || asset == info || asset is ISprite)
            && info.Sprites.Values.All(atlas => atlas is null);
    }

    private static (string Digest, int[] References)? Fingerprint(ExportCollection collection, IUnityObjectBase[] members,
        Dictionary<IUnityObjectBase, int> assets, Dictionary<(ResourceFile, ulong, ulong), string> payloads)
    {
        Dictionary<IUnityObjectBase, int> localSlots = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < members.Length; i++)
        {
            localSlots.Add(members[i], -1 - i);
        }

        using var walker = new ContentFingerprint(payloads, collection is YamlAudioExportCollection);
        walker.VisitPrimitive((int)collection.Flags);
        List<int> references = [];
        foreach (IUnityObjectBase asset in members)
        {
            walker.Collection = asset.Collection;
            walker.VisitPrimitive(asset.ClassID);
            UnityVersion version = asset.Collection.Version;
            // Keep the release series and exact generated field layout in the fingerprint.
            // A bundle built with another patch of the same stable series can contain the same asset.
            walker.VisitPrimitive(version.Type == UnityVersionType.Final
                ? $"{version.Major}.{version.Minor}"
                : version.ToString());
            walker.VisitPrimitive((int)asset.Collection.EndianType);
            walker.VisitPrimitive((int)asset.Collection.Platform);
            walker.VisitPrimitive(asset.GetBestName());
            walker.AddOptionalString(asset.GetBestExtension());
            walker.AddOptionalString(asset.AssetBundleName);
            if (asset.AssetBundleName is not null || HasLookupDirectory(asset.OriginalDirectory)
                || HasLookupDirectory(asset.OverrideDirectory))
            {
                walker.AddOptionalString(asset.OriginalPath);
                walker.AddOptionalString(asset.OverridePath);
            }

            walker.References.Clear();
            asset.WalkStandard(walker);
            if (!walker.Valid)
            {
                return null;
            }
            foreach ((int fileId, long pathId) in walker.References)
            {
                if (pathId == 0)
                {
                    references.Add(0);
                    continue;
                }
                if (asset.Collection.TryGetAsset(fileId, pathId) is not { } target)
                {
                    return null;
                }
                references.Add(localSlots.TryGetValue(target, out int slot) ? slot : GetAssetId(assets, target));
            }
        }
        return (walker.Finish(), references.ToArray());
    }

    private static bool HasLookupDirectory(string? directory) => directory is not null
        && directory.Split('/', '\\').Any(segment =>
            segment.Equals("Resources", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase));

    private static int GetAssetId(Dictionary<IUnityObjectBase, int> ids, IUnityObjectBase asset)
    {
        if (!ids.TryGetValue(asset, out int id))
        {
            ids.Add(asset, id = ids.Count + 1);
        }
        return id;
    }

    private static int ResolveAlias(Dictionary<int, int> aliases, int id)
    {
        while (id > 0 && aliases.TryGetValue(id, out int target))
        {
            id = target;
        }
        return id;
    }

    private sealed class ReferenceComparer : IEqualityComparer<int[]>
    {
        public static ReferenceComparer Instance { get; } = new();

        public bool Equals(int[]? x, int[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(int[] references)
        {
            HashCode hash = new();
            foreach (int reference in references)
            {
                hash.Add(reference);
            }
            return hash.ToHashCode();
        }
    }

    private sealed class ContentFingerprint(Dictionary<(ResourceFile File, ulong Offset, ulong Size), string> payloads,
        bool preserveAudioOffset) : AssetFingerprintWalker
    {
        public AssetCollection Collection { get; set; } = null!;
        public bool Valid { get; private set; } = true;

        public void AddOptionalString(string? value)
        {
            VisitPrimitive(value is not null);
            if (value is not null)
            {
                VisitPrimitive(value);
            }
        }

        public override bool EnterAsset(IUnityAssetBase asset)
        {
            switch (asset)
            {
                case IStreamingInfo stream:
                    AddPayload(stream.Path.String, stream.GetOffset(), stream.Size);
                    return false;
                case IStreamedResource resource:
                    if (preserveAudioOffset)
                    {
                        VisitPrimitive(resource.Offset);
                    }
                    AddPayload(resource.Source.String, resource.Offset, resource.Size);
                    return false;
                default:
                    return base.EnterAsset(asset);
            }
        }

        private void AddPayload(string path, ulong offset, ulong size)
        {
            if (path.Length == 0 && size == 0)
            {
                VisitPrimitive(offset);
                return;
            }
            if (size == 0 || path.Length == 0 || Collection.Bundle.ResolveResource(path) is not { } file
                || offset > (ulong)file.Stream.Length || size > (ulong)file.Stream.Length - offset)
            {
                Valid = false;
                return;
            }

            var key = (file, offset, size);
            if (!payloads.TryGetValue(key, out string? digest))
            {
                payloads.Add(key, digest = HashRange(file.Stream, (long)offset, (long)size));
            }
            VisitPrimitive(digest);
        }

        private static string HashRange(Stream stream, long offset, long size)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                lock (stream)
                {
                    long oldPosition = stream.Position;
                    try
                    {
                        stream.Position = offset;
                        while (size > 0)
                        {
                            int length = (int)Math.Min(buffer.Length, size);
                            stream.ReadExactly(buffer.AsSpan(0, length));
                            hash.AppendData(buffer.AsSpan(0, length));
                            size -= length;
                        }
                    }
                    finally
                    {
                        stream.Position = oldPosition;
                    }
                }
                return Convert.ToHexString(hash.GetHashAndReset());
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private sealed class DeduplicatedCollection : IExportCollection
    {
        private readonly IExportCollection _original;
        private readonly Dictionary<IUnityObjectBase, IUnityObjectBase> _targets = new(ReferenceEqualityComparer.Instance);

        public DeduplicatedCollection(IExportCollection original, IUnityObjectBase[] duplicates, IUnityObjectBase[] canonical)
        {
            _original = original;
            for (int i = 0; i < duplicates.Length; i++)
            {
                _targets.Add(duplicates[i], canonical[i]);
            }
        }

        public IEnumerable<IUnityObjectBase> Assets => _targets.Keys;
        public IEnumerable<IUnityObjectBase> ExportableAssets => [];
        public AssetCollection File => _original.File;
        public TransferInstructionFlags Flags => _original.Flags;
        public string Name => _original.Name;
        public bool Exportable => false;
        public bool Contains(IUnityObjectBase asset) => _targets.ContainsKey(asset);
        public long GetExportID(IExportContainer container, IUnityObjectBase asset) => container.GetExportID(_targets[asset]);
        public MetaPtr CreateExportPointer(IExportContainer container, IUnityObjectBase asset, bool isLocal) =>
            container.CreateExportPointer(_targets[asset]);
        public bool Export(IExportContainer container, string projectDirectory, FileSystem fileSystem) =>
            throw new NotSupportedException();
    }
}
