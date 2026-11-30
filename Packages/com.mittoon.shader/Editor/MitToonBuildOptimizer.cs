// MitToon - upload optimizer: runs on the avatar copy that is about to be uploaded (see MitToon.VRC build hook).
//  * textures that the material's shader variant never samples (features that are off) are unlinked, so they are not
//    uploaded, and saved properties of other shaders (left over from conversions) are dropped. Which textures a variant
//    samples is read from the compiled shader, so it always matches the shader code.
//  * the MitToon depth light is removed when nothing on the avatar reads the camera depth texture.
// The source assets are never changed: optimized copies are saved in a temporary folder that is deleted after the build.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MitToon.Editor
{
    public static class MitToonBuildOptimizer
    {
        const string PrefStrip = "MitToon.Build.StripUnused";
        const string PrefDepth = "MitToon.Build.DepthLightAuto";
        const string MenuStrip = "Tools/MitToon/アップロード時の最適化/使っていないテクスチャを外す (Strip Unused Textures)";
        const string MenuDepth = "Tools/MitToon/アップロード時の最適化/不要な深度ライトを外す (Remove Unneeded Depth Light)";
        public const string TempDir = "Assets/ZZZ_MitToonBuildTemp";
        const string CachePath = "Library/MitToonTextureUse.txt";
        const string DepthTex = "_CameraDepthTexture";

        public static bool StripUnused { get => EditorPrefs.GetBool(PrefStrip, true); set => EditorPrefs.SetBool(PrefStrip, value); }
        public static bool DepthLightAuto { get => EditorPrefs.GetBool(PrefDepth, true); set => EditorPrefs.SetBool(PrefDepth, value); }

        [MenuItem(MenuStrip, false, 200)] static void ToggleStrip() => StripUnused = !StripUnused;
        [MenuItem(MenuStrip, true)] static bool ToggleStripCheck() { Menu.SetChecked(MenuStrip, StripUnused); return true; }
        [MenuItem(MenuDepth, false, 201)] static void ToggleDepth() => DepthLightAuto = !DepthLightAuto;
        [MenuItem(MenuDepth, true)] static bool ToggleDepthCheck() { Menu.SetChecked(MenuDepth, DepthLightAuto); return true; }

        public class Report
        {
            public int materials, textures, stale, staleTextures;
            public bool depthLightRemoved;
            public override string ToString() =>
                $"materials {materials}, textures unlinked {textures} (+{staleTextures} from other shaders' leftovers), stale properties {stale}, depth light removed {depthLightRemoved}";
        }

        // save: stores a new material as an asset (the build needs persistent assets); null = keep it in memory (tests)
        public static Report Process(GameObject root, Action<Material> save)
        {
            var rep = new Report();
            var deps = EditorUtility.CollectDependencies(new Object[] { root });
            var animated = AnimatedMaterials(deps.OfType<AnimationClip>());

            if (DepthLightAuto)
            {
                var lights = root.GetComponentsInChildren<Light>(true).Where(l => l.name == MitToonDepthLightSetup.LightName).ToArray();
                var all = deps.OfType<Material>().Concat(root.GetComponentsInChildren<Renderer>(true).SelectMany(x => x.sharedMaterials));
                if (lights.Length > 0 && !all.Any(NeedsDepth))
                {
                    foreach (var l in lights)
                    {
                        var go = l.gameObject;
                        if (go.transform.childCount == 0 && go.GetComponents<Component>().Length == 2) Object.DestroyImmediate(go);
                        else Object.DestroyImmediate(l);
                    }
                    rep.depthLightRemoved = true;
                }
            }

            if (StripUnused)
            {
                var done = new Dictionary<Material, Material>();
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                {
                    var mats = r.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var src = mats[i];
                        if (!IsMitToon(src) || animated.Contains(src)) continue;   // a swapped-in original would upload both
                        if (!done.TryGetValue(src, out var dst))
                        {
                            dst = Optimize(src, rep);
                            if (dst != null) { save?.Invoke(dst); rep.materials++; }
                            done[src] = dst;
                        }
                        if (dst == null) continue;
                        mats[i] = dst;
                        changed = true;
                    }
                    if (changed) r.sharedMaterials = mats;
                }
            }
            SaveCache();
            return rep;
        }

        static bool IsMitToon(Material m) => m != null && m.shader != null && m.shader.name.StartsWith("MitToon/");

        static bool NeedsDepth(Material m)
        {
            if (m == null || m.shader == null) return false;
            if (IsMitToon(m)) return MitToonDepthLightSetup.UsesDepth(m);
            var used = UsedTextures(m.shader, m.shaderKeywords);
            return used == null || used.Contains(DepthTex);   // unknown: keep the light
        }

        static HashSet<Material> AnimatedMaterials(IEnumerable<AnimationClip> clips)
        {
            var set = new HashSet<Material>();
            foreach (var c in clips)
                foreach (var b in AnimationUtility.GetObjectReferenceCurveBindings(c))
                    foreach (var k in AnimationUtility.GetObjectReferenceCurve(c, b))
                        if (k.value is Material m) set.Add(m);
            return set;
        }

        // copy of src without the saved properties of other shaders and without the textures the variant never samples;
        // null when there is nothing to remove. Everything else (queue, flags, keywords) is copied as is.
        public static Material Optimize(Material src, Report rep = null)
        {
            var sh = src.shader;
            var used = UsedTextures(sh, src.shaderKeywords);
            if (used == null) return null;

            var own = new HashSet<string>();
            var drop = new List<string>();
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                string p = sh.GetPropertyName(i);
                own.Add(p);
                if (sh.GetPropertyType(i) == ShaderPropertyType.Texture && p != "_MainTex" && !used.Contains(p) && src.GetTexture(p) != null) drop.Add(p);
            }
            int stale = 0, staleTex = 0;
            var lists = new[] { "m_TexEnvs", "m_Floats", "m_Colors", "m_Ints" };
            var so = new SerializedObject(src);
            foreach (var list in lists)
            {
                var arr = so.FindProperty("m_SavedProperties." + list);
                for (int i = 0; arr != null && i < arr.arraySize; i++)
                {
                    var e = arr.GetArrayElementAtIndex(i);
                    if (own.Contains(e.FindPropertyRelative("first").stringValue)) continue;
                    stale++;
                    if (list == "m_TexEnvs" && e.FindPropertyRelative("second.m_Texture").objectReferenceValue != null) staleTex++;
                }
            }
            if (stale == 0 && drop.Count == 0) return null;

            var m = new Material(src) { name = src.name };
            var dso = new SerializedObject(m);
            foreach (var list in lists)
            {
                var arr = dso.FindProperty("m_SavedProperties." + list);
                for (int i = arr == null ? -1 : arr.arraySize - 1; i >= 0; i--)
                    if (!own.Contains(arr.GetArrayElementAtIndex(i).FindPropertyRelative("first").stringValue)) arr.DeleteArrayElementAtIndex(i);
            }
            dso.ApplyModifiedPropertiesWithoutUndo();
            foreach (var p in drop) m.SetTexture(p, null);
            if (rep != null) { rep.textures += drop.Count; rep.stale += stale; rep.staleTextures += staleTex; }
            return m;
        }

        // ---------------------------------------------------------------- textures a variant samples (compiled, cached)
        static Dictionary<string, HashSet<string>> cache;
        static bool cacheDirty;

        // the Unity light keywords a pass runs with (their texture use can differ); all variants are merged
        static readonly string[][] BaseSets = { new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "VERTEXLIGHT_ON" } };
        static readonly string[][] NoSets = { new string[0] };
        static readonly string[][] AddSets =
        {
            new[] { "POINT" }, new[] { "SPOT", "SHADOWS_DEPTH", "SHADOWS_SOFT" }, new[] { "DIRECTIONAL", "SHADOWS_SCREEN" },
            new[] { "POINT_COOKIE", "SHADOWS_CUBE", "SHADOWS_SOFT" }, new[] { "DIRECTIONAL_COOKIE" },
        };
        static readonly string[][] CasterSets = { new[] { "SHADOWS_DEPTH" }, new[] { "SHADOWS_CUBE" } };
        static readonly ShaderType[] Stages = { ShaderType.Vertex, ShaderType.Fragment, ShaderType.Hull, ShaderType.Domain, ShaderType.Geometry };

        // null when a variant does not compile (then nothing is removed)
        public static HashSet<string> UsedTextures(Shader sh, string[] keywords)
        {
            LoadCache();
            var space = sh.keywordSpace;
            var kw = keywords.Where(k => space.FindKeyword(k).isValid).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToArray();
            string key = ShaderKey(sh) + "|" + string.Join(" ", kw);
            if (cache.TryGetValue(key, out var hit)) return hit;

            var used = new HashSet<string>();
            var data = ShaderUtil.GetShaderData(sh);
            var lightMode = new ShaderTagId("LightMode");
            try
            {
                for (int s = 0; s < data.SubshaderCount; s++)
                {
                    var sub = data.GetSubshader(s);
                    for (int p = 0; p < sub.PassCount; p++)
                    {
                        EditorUtility.DisplayProgressBar("MitToon", "Checking texture use: " + sh.name, (float)p / sub.PassCount);
                        var pass = sub.GetPass(p);
                        string lm = pass.FindTagValue(lightMode).name;
                        var sets = lm == "ForwardBase" ? BaseSets : lm == "ForwardAdd" ? AddSets : lm == "ShadowCaster" ? CasterSets : NoSets;
                        foreach (var st in Stages)
                        {
                            if (!pass.HasShaderStage(st)) continue;
                            foreach (var set in sets)
                            {
                                var r = pass.CompileVariant(st, kw.Concat(set).ToArray(), ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
                                if (!r.Success) return null;
                                foreach (var b in r.TextureBindings) used.Add(b.Name);
                            }
                        }
                    }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            cache[key] = used;
            cacheDirty = true;
            return used;
        }

        static string ShaderKey(Shader sh)
        {
            string path = AssetDatabase.GetAssetPath(sh);
            string k = path + "#" + AssetDatabase.GetAssetDependencyHash(path);
            // includes are not always part of the dependency hash: add the newest write time of the shader's folder tree
            if (sh.name.StartsWith("MitToon/") && !string.IsNullOrEmpty(path))
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                long t = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Max(f => File.GetLastWriteTimeUtc(f).Ticks);
                k += "#" + t;
            }
            return k;
        }

        static void LoadCache()
        {
            if (cache != null) return;
            cache = new Dictionary<string, HashSet<string>>();
            try
            {
                if (File.Exists(CachePath))
                    foreach (var line in File.ReadAllLines(CachePath))
                    {
                        int tab = line.IndexOf('\t');
                        if (tab > 0) cache[line.Substring(0, tab)] = new HashSet<string>(line.Substring(tab + 1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                    }
            }
            catch (Exception) { cache.Clear(); }
        }

        static void SaveCache()
        {
            if (!cacheDirty) return;
            try { File.WriteAllLines(CachePath, cache.Select(kv => kv.Key + "\t" + string.Join(" ", kv.Value))); cacheDirty = false; }
            catch (Exception e) { Debug.LogWarning("[MitToon] texture use cache not saved: " + e.Message); }
        }

        // ---------------------------------------------------------------- temporary assets for the build
        public static void SaveTemp(Material m)
        {
            if (!AssetDatabase.IsValidFolder(TempDir)) AssetDatabase.CreateFolder("Assets", TempDir.Substring("Assets/".Length));
            AssetDatabase.CreateAsset(m, AssetDatabase.GenerateUniqueAssetPath(TempDir + "/" + Sanitize(m.name) + ".mat"));
        }

        public static void CleanTemp()
        {
            if (AssetDatabase.IsValidFolder(TempDir)) AssetDatabase.DeleteAsset(TempDir);
        }

        static string Sanitize(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return string.IsNullOrEmpty(s) ? "Material" : s;
        }
    }
}
