using System.Reflection;
using System.Reflection.Emit;
using AssetRipper.Assets.Metadata;
using AssetRipper.IO.Endian;
using AssetRipper.Primitives;
using AssetRipper.SourceGenerated.Classes.ClassID_89;
using AssetRipper.SourceGenerated.Classes.ClassID_141;
using AssetRipperPatcher.Patching;
using HarmonyLib;

namespace AssetRipperPatcher.Patches;

/// <summary>
/// 兼容 Unity 2020.3.43 中国版的 BuildSettings 和 Cubemap 序列化布局。
/// </summary>
internal static class ChineseUnityCompatPatch
{
    private const int PPtrSize = 12; // int fileID + long pathID
    private const int ExtraTextureFieldSize = 24; // int + int + GUID(16)

    /// <summary>
    /// BuildSettings 工厂：中国版 2020.3.43 直接使用带 <c>AuthToken</c> 的 2021 布局。
    /// </summary>
    [PatchMethod(typeof(BuildSettings), nameof(BuildSettings.Create),
        OverrideIndex = 1, PatchType = PatchType.Prefix)]
    public static bool CreateChineseBuildSettings(
        AssetInfo info, UnityVersion version, ref IBuildSettings __result)
    {
        if (IsChinese2020_3_43(version))
        {
            __result = new BuildSettings_2021(info);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Cubemap 的 Release 读取：在 <c>m_SourceTextures</c> 之前插入中国版额外字段的读取。
    /// </summary>
    [PatchMethod(typeof(Cubemap_2020_2_0_a16), nameof(Cubemap_2020_2_0_a16.ReadRelease),
        OverrideIndex = 7, PatchType = PatchType.Transpiler)]
    public static IEnumerable<CodeInstruction> CubemapReadRelease_Transpiler(
        IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        List<CodeInstruction> codes = new(instructions);

        int anchor = codes.FindIndex(static c =>
            c.opcode == OpCodes.Ldfld
            && c.operand is FieldInfo field
            && field.Name == "m_SourceTextures");
        if (anchor < 0)
        {
            throw new PatchBindingException(
                $"ChineseUnityCompatPatch: 在 {__originalMethod.FullDescription()} 的 IL 中找不到 " +
                "m_SourceTextures 字段读取。");
        }

        MethodInfo helper = typeof(ChineseUnityCompatPatch).GetMethod(
            nameof(ReadChineseCubemapExtraFields),
            BindingFlags.Static | BindingFlags.Public)!;
        List<CodeInstruction> injected =
        [
            new(OpCodes.Ldarg_0),
            new(OpCodes.Ldarg_1),
            new(OpCodes.Call, helper),
        ];
        codes.InsertRange(anchor, injected);
        return codes;
    }

    /// <summary>
    /// 如果当前剩余字节符合「24 字节额外字段 + m_SourceTextures 数组」，先把额外字段读掉。
    /// 正常布局（剩余正好是数组长度 + n * 12）不消费任何字节。
    /// </summary>
    public static void ReadChineseCubemapExtraFields(
        Cubemap_2020_2_0_a16 cubemap, ref EndianSpanReader reader)
    {
        if (!IsChinese2020_3_43(cubemap.Collection.Version)
            || !HasExtraFieldsBeforeSourceTextures(ref reader))
        {
            return;
        }

        cubemap.OriginalWidth = reader.ReadInt32();
        cubemap.OriginalHeight = reader.ReadInt32();
        cubemap.OriginalAssetGuid.ReadRelease(ref reader);
    }

    private static bool HasExtraFieldsBeforeSourceTextures(ref EndianSpanReader reader)
    {
        int remaining = reader.Length - reader.Position;
        if (remaining < 4)
        {
            return false;
        }

        EndianSpanReader normal = reader;
        int normalCount = normal.ReadInt32();
        if (normalCount >= 0 && 4L + (long)normalCount * PPtrSize == remaining)
        {
            return false;
        }

        if (remaining < ExtraTextureFieldSize + 4)
        {
            return false;
        }

        EndianSpanReader extra = reader;
        extra.Position += ExtraTextureFieldSize;
        int extraCount = extra.ReadInt32();
        return extraCount >= 0
            && 4L + (long)extraCount * PPtrSize == remaining - ExtraTextureFieldSize;
    }

    private static bool IsChinese2020_3_43(UnityVersion version)
    {
        return version.Type == UnityVersionType.China
            && version.Major == 2020
            && version.Minor == 3
            && version.Build == 43;
    }
}
