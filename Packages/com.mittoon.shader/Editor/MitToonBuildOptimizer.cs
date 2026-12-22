// MitToon - upload optimizer: runs on the avatar copy that is about to be uploaded (see MitToon.VRC build hook).
//  * textures that the material's shader variant never samples (features that are off) are unlinked, so they are not
//    uploaded, and saved properties of other shaders (left over from conversions) are dropped. Which textures a variant
//    samples is read from the compiled shader, so it always matches the shader code.
//  * the MitToon depth light is removed when nothing on the avatar reads the camera depth texture.
//  * passes that draw nothing are left out: an outline shader with both outline widths 0 becomes the one without the
//    outline pass, a 2 pass shader on a 1 pass render mode the 1 pass one, a Fur material with length 0 plain MitToon.
//  * materials that end up identical (shader, keywords, queue, every value and texture) become one material.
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
        const string PrefPasses = "MitToon.Build.SkipIdlePasses";
        const string PrefMerge = "MitToon.Build.MergeSame";
        const string MenuPasses = "Tools/MitToon/アップロード時の最適化/何も描かないパスを省く (Skip Idle Passes)";
        const string MenuMerge = "Tools/MitToon/アップロード時の最適化/同じマテリアルをまとめる (Merge Identical Materials)";
        const string PrefBake = "MitToon.Build.BakeSettings";
        const string MenuBake = "Tools/MitToon/アップロード時の最適化/設定をシェーダーに焼き込む (Bake Settings into Shader)";
        public const string TempDir = "Assets/ZZZ_MitToonBuildTemp";
        const string CachePath = "Library/MitToonTextureUse.txt";
        const string DepthTex = "_CameraDepthTexture";

        public static bool StripUnused { get => EditorPrefs.GetBool(PrefStrip, true); set => EditorPrefs.SetBool(PrefStrip, value); }
        public static bool DepthLightAuto { get => EditorPrefs.GetBool(PrefDepth, true); set => EditorPrefs.SetBool(PrefDepth, value); }
        public static bool SkipIdlePasses { get => EditorPrefs.GetBool(PrefPasses, true); set => EditorPrefs.SetBool(PrefPasses, value); }
        public static bool MergeSame { get => EditorPrefs.GetBool(PrefMerge, true); set => EditorPrefs.SetBool(PrefMerge, value); }
        // the material settings as constants in a copy of the shader: much shorter programs, so the avatar loads faster
        public static bool BakeSettings { get => EditorPrefs.GetBool(PrefBake, true); set => EditorPrefs.SetBool(PrefBake, value); }

        [MenuItem(MenuStrip, false, 200)] static void ToggleStrip() => StripUnused = !StripUnused;
        [MenuItem(MenuStrip, true)] static bool ToggleStripCheck() { Menu.SetChecked(MenuStrip, StripUnused); return true; }
        [MenuItem(MenuDepth, false, 201)] static void ToggleDepth() => DepthLightAuto = !DepthLightAuto;
        [MenuItem(MenuDepth, true)] static bool ToggleDepthCheck() { Menu.SetChecked(MenuDepth, DepthLightAuto); return true; }
        [MenuItem(MenuPasses, false, 202)] static void TogglePasses() => SkipIdlePasses = !SkipIdlePasses;
        [MenuItem(MenuPasses, true)] static bool TogglePassesCheck() { Menu.SetChecked(MenuPasses, SkipIdlePasses); return true; }
        [MenuItem(MenuMerge, false, 203)] static void ToggleMerge() => MergeSame = !MergeSame;
        [MenuItem(MenuMerge, true)] static bool ToggleMergeCheck() { Menu.SetChecked(MenuMerge, MergeSame); return true; }
        [MenuItem(MenuBake, false, 204)] static void ToggleBake() => BakeSettings = !BakeSettings;
        [MenuItem(MenuBake, true)] static bool ToggleBakeCheck() { Menu.SetChecked(MenuBake, BakeSettings); return true; }
        const string MenuPack = "Tools/MitToon/アップロード時の最適化/マスクを 1 枚にまとめる (Pack Masks, with baking)";
        [MenuItem(MenuPack, false, 205)] static void TogglePack() => MitToonShaderBake.PackMasks = !MitToonShaderBake.PackMasks;
        [MenuItem(MenuPack, true)] static bool TogglePackCheck() { Menu.SetChecked(MenuPack, MitToonShaderBake.PackMasks); return true; }

        public class Report
        {
            public int materials, textures, stale, staleTextures, simplified, merged, baked;
            public bool depthLightRemoved;
            public override string ToString() =>
                $"materials {materials}, textures unlinked {textures} (+{staleTextures} from other shaders' leftovers), stale properties {stale}, " +
                $"idle passes skipped on {simplified}, merged {merged}, settings baked on {baked}, depth light removed {depthLightRemoved}";
        }

        // Scope filesystem checks to one build. Standalone calls still see shader edits immediately.
        static Dictionary<Shader, string> shaderKeys;

        // save: stores a new material as an asset (the build needs persistent assets); null = keep it in memory (tests)
        public static Report Process(GameObject root, Action<Material> save)
        {
            var previous = shaderKeys;
            shaderKeys = new Dictionary<Shader, string>();
            try { return ProcessAvatar(root, save); }
            finally { shaderKeys = previous; }
        }

        static Report ProcessAvatar(GameObject root, Action<Material> save)
        {
            var rep = new Report();
            var deps = EditorUtility.CollectDependencies(new Object[] { root });
            var animProps = new HashSet<string>();
            var animated = AnimatedMaterials(deps.OfType<AnimationClip>(), animProps);
            var renderers = root.GetComponentsInChildren<Renderer>(true);

            if (DepthLightAuto)
            {
                var lights = root.GetComponentsInChildren<Light>(true).Where(l => l.name == MitToonDepthLightSetup.LightName).ToArray();
                var all = deps.OfType<Material>().Concat(renderers.SelectMany(x => x.sharedMaterials));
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

            // a pass can only be left out when the value that switches it on is never animated
            bool simplify = SkipIdlePasses && !animProps.Contains("_OutlineWidth") && !animProps.Contains("_Outline2Width") && !animProps.Contains("_FurVector");
            if (StripUnused || simplify || MergeSame)
            {
                var done = new Dictionary<Material, Material>();
                var byKey = new Dictionary<string, Material>();
                foreach (var r in renderers)
                {
                    var mats = r.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var src = mats[i];
                        if (!IsMitToon(src) || animated.Contains(src)) continue;   // a swapped-in original would upload both
                        if (!done.TryGetValue(src, out var dst))
                            done[src] = dst = Build(src, simplify, rep, save, byKey);
                        if (dst == src) continue;
                        mats[i] = dst;
                        changed = true;
                    }
                    if (changed) r.sharedMaterials = mats;
                }
            }
            if (BakeSettings) rep.baked = MitToonShaderBake.Process(root, animated, animProps, save, null, save == null ? null : (Action<Texture2D>)SaveTempTexture);
            SaveCache();
            return rep;
        }

        // the material src is replaced with: a simpler shader, unsampled textures off, then the first identical one
        static Material Build(Material src, bool simplify, Report rep, Action<Material> save, Dictionary<string, Material> byKey)
        {
            var cur = src;
            bool fresh = false;
            if (simplify)
            {
                var s = Simplified(src);
                if (s != null) { cur = s; fresh = true; rep.simplified++; }
            }
            if (StripUnused)
            {
                var o = Optimize(cur, rep);
                if (o != null) { if (fresh) Object.DestroyImmediate(cur); cur = o; fresh = true; }
            }
            if (MergeSame)
            {
                string key = Key(cur);
                if (byKey.TryGetValue(key, out var same)) { if (fresh) Object.DestroyImmediate(cur); rep.merged++; return same; }
                byKey[key] = cur;
            }
            if (fresh) { save?.Invoke(cur); rep.materials++; }
            return cur;
        }

        // copy of src on the shader without the passes that draw nothing for it; null when it already is the simplest
        public static Material Simplified(Material src)
        {
            var sh = src.shader;
            string name = sh.name, target;
            bool fur = name == MitToonShaderGUI.FurShader;
            if (fur)
            {
                if (src.GetVector("_FurVector").w > 0) return null;
                target = MitToonShaderGUI.BaseShaderName;   // Fur is MitToon (1 pass, no tessellation) + the fur fins
            }
            else if (Array.IndexOf(MitToonShaderGUI.AllShaderNames, name) >= 0)
            {
                bool outline = MitToonShaderGUI.IsOutlineShader(sh) && (src.GetFloat("_OutlineWidth") > 0 || src.GetFloat("_Outline2Width") > 0);
                bool two = src.HasProperty("_RenderMode") && MitToonShaderGUI.IsTwoPassMode(Mathf.RoundToInt(src.GetFloat("_RenderMode")));
                target = MitToonShaderGUI.ShaderNameFor(outline, two, MitToonShaderGUI.IsTessShader(sh), MitToonShaderGUI.IsLiteShader(sh));
            }
            else return null;
            if (target == name) return null;
            var ts = Shader.Find(target);
            if (ts == null) return null;
            var m = new Material(src) { name = src.name };
            int q = src.renderQueue;
            // transparent fur had lifted the queue: without the fur, back to the base mode's own
            int baseMode = src.HasProperty("_RenderMode") ? Mathf.RoundToInt(src.GetFloat("_RenderMode")) : 0;
            if (fur && baseMode <= 1 && q == (int)UnityEngine.Rendering.RenderQueue.Transparent) q = baseMode == 1 ? (int)UnityEngine.Rendering.RenderQueue.AlphaTest : -1;
            m.shader = ts;
            m.renderQueue = q;
            if (fur && m.HasProperty("_NoiseBlur")) m.SetFloat("_NoiseBlur", 0);   // Fur has no clean blur: keep it off on MitToon too
            MitToonShaderGUI.SyncKeywords(m);
            return m;
        }

        // everything that makes two materials draw differently
        public static string Key(Material m)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var sh = m.shader;
            var sb = new System.Text.StringBuilder();
            sb.Append(sh.name).Append('|').Append(m.renderQueue).Append('|').Append(m.enableInstancing).Append(m.doubleSidedGI).Append((int)m.globalIlluminationFlags)
              .Append('|').Append(m.GetTag("VRCFallback", false, "")).Append('|');   // (what others see with shaders blocked)
            foreach (var k in m.shaderKeywords.OrderBy(x => x, StringComparer.Ordinal)) sb.Append(k).Append(',');
            foreach (var p in new[] { "Always", "ForwardBase", "ForwardAdd", "ShadowCaster" }) sb.Append(m.GetShaderPassEnabled(p) ? '1' : '0');
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                string p = sh.GetPropertyName(i);
                sb.Append('|').Append(p).Append('=');
                switch (sh.GetPropertyType(i))
                {
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector:
                        var v = m.GetVector(p); sb.Append(v.x.ToString("R", ci)).Append(',').Append(v.y.ToString("R", ci)).Append(',').Append(v.z.ToString("R", ci)).Append(',').Append(v.w.ToString("R", ci)); break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        sb.Append(m.GetFloat(p).ToString("R", ci)); break;
                    case ShaderPropertyType.Int:
                        sb.Append(m.GetInteger(p)); break;
                    case ShaderPropertyType.Texture:
                        var t = m.GetTexture(p);
                        sb.Append(t == null ? 0 : t.GetInstanceID());
                        var st = m.GetTextureScale(p); var of = m.GetTextureOffset(p);
                        sb.Append(',').Append(st.x.ToString("R", ci)).Append(',').Append(st.y.ToString("R", ci)).Append(',').Append(of.x.ToString("R", ci)).Append(',').Append(of.y.ToString("R", ci)); break;
                }
            }
            return sb.ToString();
        }

        static void AddProperty(HashSet<string> props, EditorCurveBinding binding)
        {
            const string prefix = "material.";
            if (!binding.propertyName.StartsWith(prefix, StringComparison.Ordinal)) return;
            string p = binding.propertyName.Substring(prefix.Length);
            int d = p.IndexOf('.');
            props.Add(d < 0 ? p : p.Substring(0, d));
        }

        static bool IsMitToon(Material m) => m != null && m.shader != null && m.shader.name.StartsWith("MitToon/");

        static bool NeedsDepth(Material m)
        {
            if (m == null || m.shader == null) return false;
            if (IsMitToon(m)) return MitToonDepthLightSetup.UsesDepth(m);
            var used = UsedTextures(m.shader, m.shaderKeywords);
            return used == null || used.Contains(DepthTex);   // unknown: keep the light
        }

        static HashSet<Material> AnimatedMaterials(IEnumerable<AnimationClip> clips, HashSet<string> props)
        {
            var set = new HashSet<Material>();
            foreach (var c in clips)
            {
                foreach (var b in AnimationUtility.GetCurveBindings(c)) AddProperty(props, b);
                foreach (var b in AnimationUtility.GetObjectReferenceCurveBindings(c))
                {
                    // A texture swapped by an object curve must remain a separate shader input.
                    AddProperty(props, b);
                    foreach (var k in AnimationUtility.GetObjectReferenceCurve(c, b))
                        if (k.value is Material m) set.Add(m);
                }
            }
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
            string shaderKey = ShaderKey(sh) + "|", key = shaderKey + string.Join(" ", kw);
            if (cache.TryGetValue(key, out var hit)) return hit;

            var used = new HashSet<string>();
            var data = ShaderUtil.GetShaderData(sh);
            try
            {
                for (int s = 0; s < data.SubshaderCount; s++)
                {
                    var sub = data.GetSubshader(s);
                    for (int p = 0; p < sub.PassCount; p++)
                    {
                        EditorUtility.DisplayProgressBar("MitToon", "Checking texture use: " + sh.name, (float)p / sub.PassCount);
                        var pass = sub.GetPass(p);
                        string lm = MitToonShaderBake.LightModeOf(pass);   // the tag's case can differ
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
            // results of older versions of this shader are never read again
            string own = AssetDatabase.GetAssetPath(sh) + "#";
            foreach (var old in cache.Keys.Where(k => k.StartsWith(own, StringComparison.Ordinal) && !k.StartsWith(shaderKey, StringComparison.Ordinal)).ToList()) cache.Remove(old);
            cache[key] = used;
            cacheDirty = true;
            return used;
        }

        static string ShaderKey(Shader sh)
        {
            if (shaderKeys != null && shaderKeys.TryGetValue(sh, out var key)) return key;
            string path = AssetDatabase.GetAssetPath(sh);
            string k = path + "#" + AssetDatabase.GetAssetDependencyHash(path);
            // includes are not always part of the dependency hash: add the newest write time of the shader's folder tree
            if (sh.name.StartsWith("MitToon/") && !string.IsNullOrEmpty(path))
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                long t = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => File.GetLastWriteTimeUtc(f).Ticks).DefaultIfEmpty().Max();
                k += "#" + t;
            }
            if (shaderKeys != null) shaderKeys[sh] = k;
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

        public static void SaveTempTexture(Texture2D t)
        {
            if (!AssetDatabase.IsValidFolder(TempDir)) AssetDatabase.CreateFolder("Assets", TempDir.Substring("Assets/".Length));
            AssetDatabase.CreateAsset(t, AssetDatabase.GenerateUniqueAssetPath(TempDir + "/" + Sanitize(t.name) + ".asset"));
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
