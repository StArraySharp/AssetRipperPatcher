using AssetRipper.Assets;
using AssetRipper.Assets.Cloning;
using AssetRipper.Assets.Metadata;
using AssetRipper.Import.AssetCreation;
using AssetRipper.Import.Logging;
using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.IO.Endian;
using AssetRipper.IO.Files.SerializedFiles;
using AssetRipper.Primitives;
using AssetRipper.SerializationLogic;
using AssetRipperPatcher.Patching;

namespace AssetRipperPatcher.Patches;

/// <summary>
/// Let GameAssetFactory handle valid layouts, padding and Unity 6 PlayerSettings
/// trailers first. Only retry engine type trees that AR still reports as failed.
/// </summary>
internal static class TypeTreeReadPatch
{
    private static int s_attempts;
    private static int s_recovered;
    private static int s_failed;

    private static readonly HashSet<string> LoggedFailures = new();
    private static readonly object LoggedFailuresLock = new();

    /// <summary>容错读取的累计统计。</summary>
    public static (int Attempts, int Recovered, int Failed) LenientStats =>
        (Volatile.Read(ref s_attempts), Volatile.Read(ref s_recovered), Volatile.Read(ref s_failed));

    public static void ReportLenientStats()
    {
        (int attempts, int recovered, int failed) = LenientStats;
        if (attempts == 0)
        {
            return;
        }
        Console.WriteLine($"[TypeTreeRead] lenient retry: attempts={attempts} recovered={recovered} failed={failed}");
    }

    [PatchMethod(typeof(GameAssetFactory), "TryReadNormalObject")]
    public static void RecoverFailedTree(AssetInfo assetInfo, ReadOnlySpan<byte> assetData, UnityVersion version,
        ref string? error, ref IUnityObjectBase __result)
    {
        // Leave the first failed patch-version read to AR, which retries the next build.
        if (error is null || __result is not TypeTreeObject instance
            || (version.Type == UnityVersionType.Patch && version == assetInfo.Collection.Version))
            return;

        // GameAssetFactory.CreateAsset uses ITypeResolver.Null for engine type trees.
        bool release = instance.Collection.Flags.IsRelease();
        SerializableStructure fields = release ? instance.ReleaseFields : instance.EditorFields;
        EndianSpanReader reader = new(assetData, instance.Collection.EndianType);
        Interlocked.Increment(ref s_attempts);
        try
        {
            bool thermalLayout = release && instance.IsPlayerSettings
                && TryReadThermalLayout(fields, reader, instance);
            (int read, int skipped) = thermalLayout
                ? (fields.Fields.Length, 0)
                : ReadLeniently(fields, ref reader, instance);

            // A complete read with unrecognized trailing data is not a field failure.
            if (read == 0 || (!thermalLayout && skipped == 0 && reader.Position != reader.Length))
            {
                Interlocked.Increment(ref s_failed);
                return;
            }

            SerializableStructure target = release ? instance.EditorFields : instance.ReleaseFields;
            if (!ReferenceEquals(fields, target))
            {
                if (instance.IsPlayerSettings && !thermalLayout && read < fields.Fields.Length)
                {
                    // A partial retry can lose alignment. Do not copy arbitrary platform flags.
                    foreach (string key in new[] { "companyName", "productName" })
                        if (fields.ContainsField(key) && target.ContainsField(key))
                            target[key].AsString = fields[key].AsString;
                }
                else
                    target.CopyValues(fields, new PPtrConverter(instance.Collection, instance.Collection));
            }

            error = null;
            Interlocked.Increment(ref s_recovered);
            LogOnce($"ok:{instance.ClassName}:{instance.PathID}",
                $"[TypeTreeRead] '{instance.ClassName}' (PathID {instance.PathID}) recovered {read} field(s), {skipped} skipped.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Interlocked.Increment(ref s_failed);
            LogOnce($"fail:{instance.ClassName}:{instance.PathID}",
                $"[TypeTreeRead] '{instance.ClassName}' (PathID {instance.PathID}) lenient read failed: {ex.Message}");
        }
    }

    // Some Unity 6 patch releases added iOS thermal throttling before
    // disableDepthAndStencilBuffers without updating the bundled TPK.
    private static bool TryReadThermalLayout(SerializableStructure structure, EndianSpanReader reader,
        TypeTreeObject owner)
    {
        if (owner.Collection.Version.Major != 6000 || structure.ContainsField("adjustIOSFPSUsingThermalState"))
            return false;
        var values = new SerializableValue[structure.Fields.Length];
        bool inserted = false;
        try
        {
            for (int i = 0; i < values.Length; i++)
            {
                var field = structure.Type.Fields[i];
                if (field.Name == "disableDepthAndStencilBuffers")
                {
                    if (!TrySkipThermalSettings(ref reader)) return false;
                    inserted = true;
                }
                values[i].Read(ref reader, owner.Collection.Version, owner.Collection.Flags,
                    structure.Depth, field, ITypeResolver.Null);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or OverflowException)
        {
            return false;
        }
        if (!inserted || reader.Length - reader.Position is not (0 or 4)) return false;
        values.CopyTo(structure.Fields, 0);
        return true;
    }

    internal static bool TrySkipThermalSettings(ref EndianSpanReader reader)
    {
        EndianSpanReader probe = reader;
        if (probe.Length - probe.Position < 12 || probe.ReadByte() > 1) return false;
        probe.Align();
        int serious = probe.ReadInt32();
        int critical = probe.ReadInt32();
        if (serious is < 1 or > 240 || critical < 1 || critical > serious) return false;
        reader.Position = probe.Position;
        return true;
    }

    /// <summary>
    /// Read fields one at a time, keeping every one that fits.
    ///
    /// <para>A field that overruns is left at its default and reading resumes one byte
    /// past its own start, so a single bad string cannot shift every following field
    /// by its whole length. The walk stops when the buffer is exhausted, and each step
    /// advances by at least one byte, so it always terminates.</para>
    /// </summary>
    private static (int Read, int Skipped) ReadLeniently(SerializableStructure structure,
        ref EndianSpanReader reader, TypeTreeObject owner)
    {
        int limit = reader.Length;
        SerializableValue[] fields = structure.Fields;
        int read = 0;
        int skipped = 0;
        for (int i = 0; i < fields.Length && reader.Position < limit; i++)
        {
            SerializableType.Field etalon = structure.Type.Fields[i];
            int before = reader.Position;
            try
            {
                fields[i].Read(ref reader, owner.Collection.Version, owner.Collection.Flags,
                    structure.Depth, etalon, ITypeResolver.Null);
                if (reader.Position > before)
                {
                    read++;
                }
                else
                {
                    reader.Position = Math.Min(before + 1, limit);
                    skipped++;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                reader.Position = Math.Min(before + 1, limit);
                skipped++;
            }
        }
        return (read, skipped);
    }

    private static void LogOnce(string key, string message)
    {
        lock (LoggedFailuresLock)
        {
            if (!LoggedFailures.Add(key))
            {
                return;
            }
        }
        Logger.Warning(LogCategory.Import, message);
    }
}
