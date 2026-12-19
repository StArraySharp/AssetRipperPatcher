#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEditor;
using UnityEngine;

// Place in Assets/Editor. Runs only when the menu command is selected.
public static class RepairExportedTmp
{
    const string Menu = "Tools/AssetRipper/一键修复 TMP 文字显示";
    const string ShaderFolder = "Assets/AssetRipperPatcher/TMP Shaders";
    static readonly string[] Roots = { "Assets" };

    [MenuItem(Menu, true)]
    static bool CanRun() => !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling;

    [MenuItem(Menu)]
    public static void Run()
    {
        if (!CanRun()) return;
        // Shader.Find is ambiguous here. Both files declare the same ShaderLab name.
        var targets = new Dictionary<string, Shader>();
        if (AssetDatabase.IsValidFolder(ShaderFolder))
        {
            foreach (string id in AssetDatabase.FindAssets("t:Shader", new[] { ShaderFolder }))
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(id));
                if (shader && shader.name.StartsWith("TextMeshPro/", StringComparison.Ordinal)
                    && shader.isSupported && !ShaderUtil.ShaderHasError(shader))
                    targets[shader.name] = shader;
            }
        }
        if (!targets.ContainsKey("TextMeshPro/Distance Field"))
        {
            Debug.LogError("[TMP 修复] 未找到可用的 " + ShaderFolder + "/TMP_SDF.shader，请检查文件和编译错误。");
            return;
        }

        var replacements = new Dictionary<Shader, Shader>();
        foreach (string id in AssetDatabase.FindAssets("t:Shader", Roots))
        {
            string path = AssetDatabase.GUIDToAssetPath(id);
            if (!path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) || path.StartsWith(ShaderFolder + "/")) continue;
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (!shader || !targets.TryGetValue(shader.name, out var target)) continue;
            using (var reader = File.OpenText(path))
                if (reader.ReadLine()?.Contains("Reconstructed ShaderLab by ShaderRipper") == true)
                    replacements[shader] = target;
        }

        var changed = new HashSet<Material>();
        int cached = 0, refreshed = 0, failed = 0;
        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("修复 TMP 材质");
        try
        {
            var ids = new HashSet<string>(AssetDatabase.FindAssets("t:Material", Roots));
            ids.UnionWith(AssetDatabase.FindAssets("t:TMP_FontAsset", Roots));
            foreach (string id in ids)
            {
                string path = AssetDatabase.GUIDToAssetPath(id);
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext != ".mat" && ext != ".asset") continue;
                try
                {
                    foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(path))
                    {
                        if (!(obj is Material mat) || !mat.shader || !replacements.TryGetValue(mat.shader, out var target)) continue;
                        Undo.RecordObject(mat, "修复 TMP 材质");
                        mat.shader = target;
                        EditorUtility.SetDirty(mat);
                        changed.Add(mat);
                        AssetDatabase.SaveAssetIfDirty(mat);
                        Debug.Log("[TMP 修复] " + path + " → " + AssetDatabase.GetAssetPath(target), mat);
                    }
                }
                catch (Exception ex) { failed++; Debug.LogWarning("[TMP 修复] " + path + " " + ex.Message); }
            }
        }
        finally { Undo.CollapseUndoOperations(group); }

        // TMP caches clones by source material and atlas. A shader change alone can leave
        // these clones using the previous shader until the scene is reloaded.
        foreach (var mat in Resources.FindObjectsOfTypeAll<Material>())
        {
            if (EditorUtility.IsPersistent(mat) || !mat.shader || !replacements.TryGetValue(mat.shader, out var target)) continue;
            mat.shader = target;
            cached++;
        }

        int stale = RemoveBrokenOSFallbacks();
        foreach (var mat in changed)
            TMPro_EventManager.ON_MATERIAL_PROPERTY_CHANGED(true, mat);

        foreach (var text in Resources.FindObjectsOfTypeAll<TMP_Text>())
        {
            if (!text || !text.isActiveAndEnabled || EditorUtility.IsPersistent(text)
                || !text.gameObject.scene.isLoaded || !text.font) continue;
            try
            {
                // A failed preferred-width calculation can leave TMP in measurement mode.
                // Complete a new measurement before asking for the fallback submesh.
                text.GetPreferredValues(float.PositiveInfinity, float.PositiveInfinity);
                text.UpdateMeshPadding();
                text.SetAllDirty();
                text.ForceMeshUpdate(false, true);
                refreshed++;
            }
            catch (Exception ex)
            {
                failed++;
                Debug.LogWarning("[TMP 修复] 无法刷新 " + text.name + " " + ex.Message, text);
            }
        }
        SceneView.RepaintAll();
        Debug.Log($"[TMP 修复] 更新材质 {changed.Count}，临时材质 {cached}，移除失效系统字体缓存 {stale}，刷新文本 {refreshed}，失败 {failed}。");
    }

    // Unity 6.7 keeps OS fallbacks in an editor singleton across domain reloads.
    // Only evict broken in-memory entries. Never clear or destroy a font asset's atlas.
    static int RemoveBrokenOSFallbacks()
    {
        try
        {
            var property = typeof(TMP_Settings).GetProperty("osFallbackFontAssets", BindingFlags.Static | BindingFlags.NonPublic);
            if (!(property?.GetValue(null) is List<TMP_FontAsset> fonts)) return 0;
            int removed = fonts.RemoveAll(font =>
            {
                if (!font) return true;
                var pages = font.atlasTextures;
                if (pages == null || pages.Length < font.atlasTextureCount) return true;
                for (int i = 0; i < font.atlasTextureCount; i++)
                    if (!pages[i]) return true;
                return false;
            });
            if (removed > 0)
            {
                foreach (var font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                    if (EditorUtility.IsPersistent(font)) font.ReadFontAssetDefinition();
            }
            return removed;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[TMP 修复] 无法刷新系统字体缓存，请重启编辑器。" + ex.Message);
            return 0;
        }
    }
}
#endif
