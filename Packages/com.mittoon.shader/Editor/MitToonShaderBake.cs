using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MitToon.Editor
{
    // Upload optimization: the material settings written into a copy of the shader as constants. The compiler then drops
    // every feature the material does not use, so the programs the GPU driver builds when the avatar loads are much
    // shorter (a typical material: about 40% of the instructions). The look is the same: the constants are the
    // material's own values. Materials with the same shader and keywords share one copy; only the settings that are the
    // same on all of them become constants, the rest (and everything an animation changes) stay material values.
    public static class MitToonShaderBake
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        const string BakedPrefix = "Hidden/MitToon Baked/";

        public static StringBuilder DevLog;   // tests

        public static bool IsBaked(Shader s) => s != null && s.name.StartsWith(BakedPrefix);

        // replaces the materials of the avatar's renderers with baked copies. skip: materials to leave alone (swapped in
        // by animations); animProps: material properties an animation changes. save: stores new assets (null: in memory)
        public static int Process(GameObject root, HashSet<Material> skip, HashSet<string> animProps, Action<Material> save, Action<Shader, string> saveShader,
                                  Action<Texture2D> saveTex = null)
        {
            var packCache = new Dictionary<string, Texture2D>();
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var mats = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null && !skip.Contains(m)).Distinct()
                                .GroupBy(m => m.shader).Where(g => Bakeable(g.Key)).SelectMany(g => g);
            var map = new Dictionary<Material, Material>();
            foreach (var group in mats.GroupBy(GroupKey))
            {
                var list = group.ToList();
                try
                {
                    var sh = Bake(list, animProps, saveShader, out var packs, null, PackMasks);
                    if (sh == null) continue;
                    foreach (var m in list)
                    {
                        var c = new Material(m) { name = m.name };
                        int q = m.renderQueue;
                        var kw = m.shaderKeywords;
                        c.shader = sh;
                        c.renderQueue = q;
                        c.shaderKeywords = kw;
                        ApplyPacks(c, packs, saveTex, packCache);
                        save?.Invoke(c);
                        map[m] = c;
                    }
                }
                catch (Exception e) { Debug.LogWarning("[MitToon] settings not baked for " + list[0].name + ": " + e.Message); }
            }
            foreach (var r in renderers)
            {
                var ms = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < ms.Length; i++)
                    if (ms[i] != null && map.TryGetValue(ms[i], out var b)) { ms[i] = b; changed = true; }
                if (changed) r.sharedMaterials = ms;
            }
            return map.Count;
        }

        static bool Bakeable(Shader sh)
        {
            if (sh == null || !sh.name.StartsWith("MitToon/")) return false;
            if (MitToonShaderGUI.IsLiteShader(sh)) return false;   // Lite materials share one set of programs: baking would split it
            string path = AssetDatabase.GetAssetPath(sh);
            return !string.IsNullOrEmpty(path) && path.EndsWith(".shader") && File.ReadAllText(Path.GetFullPath(path)).Contains("#include \"Include/MitToonPassBIRP.hlsl\"");
        }

        static string GroupKey(Material m)
        {
            var kw = m.shaderKeywords.Where(k => m.shader.keywordSpace.FindKeyword(k).isValid).OrderBy(k => k, StringComparer.Ordinal);
            return m.shader.name + "|" + string.Join(" ", kw);
        }

        // the baked copy of the group's shader (null when nothing to bake or it does not compile)
        public static Shader Bake(IList<Material> group, HashSet<string> animProps, Action<Shader, string> saveShader, Predicate<string> only = null) =>
            Bake(group, animProps, saveShader, out _, only, false);

        // packs: the single channel masks that go into one RGBA texture each (_MitToonPack0..3), filled by ApplyPacks
        public static Shader Bake(IList<Material> group, HashSet<string> animProps, Action<Shader, string> saveShader, out List<string[]> packs,
                                  Predicate<string> only, bool pack)
        {
            packs = new List<string[]>();
            var src = group[0].shader;
            string path = AssetDatabase.GetAssetPath(src);
            string dir = Path.GetDirectoryName(path).Replace('\\', '/');
            string inputPath = dir + "/Include/MitToonInput.hlsl";
            if (!File.Exists(Path.GetFullPath(inputPath))) return null;
            var consts = Constants(group, animProps);
            if (only != null) consts = consts.Where(kv => only(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            var plan = pack ? PlanPacks(group, animProps) : new List<string[]>();
            var sh = TryBake(src, path, dir, inputPath, consts, group[0], saveShader, plan, false);
            // settings that leave a pass no use of the main texture (an alpha mask that replaces the alpha, a black main
            // colour ...) leave its sampler, which the masks share, without a texture (an error): once more with that use kept
            if (sh == null) sh = TryBake(src, path, dir, inputPath, consts, group[0], saveShader, plan, true);
            if (sh == null && plan.Count > 0)
            {
                plan = new List<string[]>();   // packing did not compile: without it
                sh = TryBake(src, path, dir, inputPath, consts, group[0], saveShader, plan, true);
            }
            if (sh != null) packs = plan;
            if (sh == null) Debug.LogWarning("[MitToon] settings not baked (the baked shader did not compile): " + group[0].name + " keeps the normal shader");
            return sh;
        }

        static Shader TryBake(Shader src, string path, string dir, string inputPath, Dictionary<string, Vector4> consts, Material sample, Action<Shader, string> saveShader,
                              List<string[]> packs, bool keepMain)
        {
            if (consts.Count == 0 && packs.Count == 0) return null;
            string input = BakedInput(File.ReadAllText(Path.GetFullPath(inputPath)).Replace("\r\n", "\n"), consts, out int baked);
            if (baked == 0 && packs.Count == 0) return null;
            input = PackedInput(input, packs);
            if (keepMain) input = "#define LUMI_KEEP_MAINTEX 1\n" + input;   // (MitToonSurface.hlsl)

            // the baked input goes where the platform include would read it (after the pass's own defines); its include
            // guard makes the original one a no-op
            const string passInc = "#include \"Include/MitToonPassBIRP.hlsl\"";
            string pre = "#include \"UnityCG.cginc\"\n#include \"UnityLightingCommon.cginc\"\n#include \"AutoLight.cginc\"\n// ---- MitToon baked material settings\n" + input + "\n// ----\n";
            string text = File.ReadAllText(Path.GetFullPath(path)).Replace("\r\n", "\n");
            text = text.Replace(passInc, pre + passInc);
            // the fur's settings are declared in its own include
            const string furInc = "#include \"Include/MitToonFur.hlsl\"";
            if (text.Contains(furInc)) text = text.Replace(furInc, BakedFur(File.ReadAllText(Path.GetFullPath(dir + "/Include/MitToonFur.hlsl")).Replace("\r\n", "\n"), consts));
            text = text.Replace("#include \"Include/", "#include \"" + dir + "/Include/");
            text = Regex.Replace(text, @"^\s*CustomEditor\s+.*$", "", RegexOptions.Multiline);
            // no Unity fallback (it would ship the Standard shader's programs too); VRChat uses the VRCFallback tag
            text = Regex.Replace(text, @"^(\s*)Fallback\s+""[^""]*""", "$1Fallback Off", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (packs.Count > 0)
            {
                var props = new StringBuilder();
                for (int i = 0; i < packs.Count; i++) props.Append("\n        [HideInInspector] _MitToonPack" + i + " (\"Packed Masks " + i + "\", 2D) = \"white\" {}");
                var pm = Regex.Match(text, @"Properties\s*\{");
                if (!pm.Success) return null;
                text = text.Insert(pm.Index + pm.Length, props.ToString());
            }
            return Finish(src, text, sample, saveShader, true);
        }

        static Shader Finish(Shader src, string text, Material sample, Action<Shader, string> saveShader, bool pruneIdle)
        {
            string hash = Hash(text);
            string name = BakedPrefix + src.name.Substring("MitToon/".Length) + " " + hash;
            text = Regex.Replace(text, "^Shader\\s+\"[^\"]*\"", "Shader \"" + name + "\"", RegexOptions.Multiline);

            var existing = Shader.Find(name);
            if (existing != null && IsBaked(existing) && AssetDatabase.Contains(existing) && !ShaderUtil.ShaderHasError(existing)) return existing;   // same settings already baked
            var sh = Write(text, hash, saveShader, out string p);
            if (sh == null) return null;
            if (ShaderUtil.ShaderHasError(sh) || !Compiles(sh, sample))
            {
                DevLog?.AppendLine("  [dev] " + sh.name + ": " + string.Join(" | ", ShaderUtil.GetShaderMessages(sh).Where(x => x.severity == ShaderCompilerMessageSeverity.Error).Select(x => x.message + " (" + Path.GetFileName(x.file) + ":" + x.line + ")")));
                AssetDatabase.DeleteAsset(p);
                return null;
            }
            if (!pruneIdle) return sh;
            // passes the settings switch off for good (they would still be loaded and drawn, doing nothing): removed
            var idle = IdlePasses(sh, sample);
            DevLog?.AppendLine($"  [dev] {sh.name}: idle {string.Join(", ", idle.Select(x => x.name + "#" + x.nth))}");
            if (idle.Count == 0) return sh;
            string pruned = RemovePasses(text, idle);
            var sh2 = Finish(src, Regex.Replace(pruned, "^Shader\\s+\"[^\"]*\"", "Shader \"" + src.name + "\"", RegexOptions.Multiline), sample, saveShader, false);
            if (sh2 == null) return sh;
            AssetDatabase.DeleteAsset(p);
            return sh2;
        }

        // the passes (by name and occurrence) whose vertex program does nothing for every light the pass runs with
        static List<(string name, int nth)> IdlePasses(Shader sh, Material m)
        {
            var res = new List<(string, int)>();
            var kw = m.shaderKeywords.Where(k => sh.keywordSpace.FindKeyword(k).isValid).ToArray();
            var sub = ShaderUtil.GetShaderData(sh).GetSubshader(0);
            var lightMode = new ShaderTagId("LightMode");
            var seen = new Dictionary<string, int>();
            for (int i = 0; i < sub.PassCount; i++)
            {
                var pass = sub.GetPass(i);
                string name = pass.Name;
                seen.TryGetValue(name, out int nth); seen[name] = nth + 1;
                if (!pass.HasShaderStage(ShaderType.Vertex)) continue;
                // tessellation: the vertex program only hands the points on (always short), the domain program does the work
                var stage = pass.HasShaderStage(ShaderType.Domain) ? ShaderType.Domain : ShaderType.Vertex;
                string lm = LightModeOf(pass);
                string[][] sets = lm == "ForwardBase" ? new[] { new[] { "DIRECTIONAL", "SHADOWS_SCREEN", "LIGHTPROBE_SH" }, new[] { "DIRECTIONAL", "VERTEXLIGHT_ON" } }
                    : lm == "ForwardAdd" ? new[] { new[] { "POINT" }, new[] { "SPOT", "SHADOWS_DEPTH" }, new[] { "DIRECTIONAL" }, new[] { "POINT_COOKIE", "SHADOWS_CUBE" }, new[] { "DIRECTIONAL_COOKIE" } }
                    : null;   // the caster and anything else stay
                if (sets == null) continue;
                bool all = true;
                foreach (var set in sets)
                {
                    var r = pass.CompileVariant(stage, kw.Concat(set).ToArray(), ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
                    DevLog?.AppendLine($"  [dev] {name}#{nth} {string.Join(" ", set)} {stage} {(r.Success ? r.ShaderData.Length : -1)} bytes");
                    if (!r.Success || r.ShaderData.Length > (stage == ShaderType.Domain ? IdleDomainBytes : IdleBytes)) { all = false; break; }
                }
                if (all) res.Add((name, nth));
            }
            // never every forward base pass: the material must still draw
            int bases = Enumerable.Range(0, sub.PassCount).Count(i => LightModeOf(sub.GetPass(i)) == "ForwardBase");
            if (res.Count(r => Enumerable.Range(0, sub.PassCount).Any(i => sub.GetPass(i).Name == r.Item1 && LightModeOf(sub.GetPass(i)) == "ForwardBase")) >= bases) res.Clear();
            return res;
        }

        internal static string LightModeOf(ShaderData.Pass pass)
        {
            string lm = pass.FindTagValue(new ShaderTagId("LightMode")).name ?? "";
            foreach (var k in new[] { "ForwardBase", "ForwardAdd", "ShadowCaster", "Always" })
                if (string.Equals(lm, k, StringComparison.OrdinalIgnoreCase)) return k;
            return lm;
        }

        // a vertex program that only sends the triangle away (an idle pass) compiles to a few hundred bytes
        public const int IdleBytes = 1500;
        public const int IdleDomainBytes = 2000;   // (with the patch's inputs; one that draws has 4000 and more)

        static string RemovePasses(string text, List<(string name, int nth)> idle)
        {
            foreach (var g in idle.GroupBy(x => x.name))
                foreach (int nth in g.Select(x => x.nth).OrderByDescending(x => x))
                {
                    var ms = Regex.Matches(text, "Name\\s+\"" + Regex.Escape(g.Key) + "\"");
                    if (nth >= ms.Count) continue;
                    int at = ms[nth].Index;
                    int start = text.LastIndexOf("Pass", at, StringComparison.Ordinal);
                    int open = text.IndexOf('{', start);
                    if (start < 0 || open < 0 || open > at) continue;
                    int depth = 0, end = -1;
                    for (int i = open; i < text.Length; i++)
                    {
                        if (text[i] == '{') depth++;
                        else if (text[i] == '}' && --depth == 0) { end = i + 1; break; }
                    }
                    if (end < 0) continue;
                    text = text.Remove(start, end - start);
                    if (g.Key == "FORWARD_FX") text = Regex.Replace(text, @"^\s*GrabPass\s*\{\s*""_MitToonFXGrab""[^\n]*\n", "", RegexOptions.Multiline);
                }
            return text;
        }

        static Shader Write(string text, string hash, Action<Shader, string> saveShader, out string p)
        {
            if (!AssetDatabase.IsValidFolder(MitToonBuildOptimizer.TempDir)) AssetDatabase.CreateFolder("Assets", MitToonBuildOptimizer.TempDir.Substring("Assets/".Length));
            p = MitToonBuildOptimizer.TempDir + "/MitToonBaked_" + hash + ".shader";
            File.WriteAllText(p, text);
            AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceSynchronousImport);
            var sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
            saveShader?.Invoke(sh, p);
            return sh;
        }

        // the base, add and caster programs of the material's variant compile
        static bool Compiles(Shader sh, Material m)
        {
            var kw = m.shaderKeywords.Where(k => sh.keywordSpace.FindKeyword(k).isValid).ToArray();
            var sub = ShaderUtil.GetShaderData(sh).GetSubshader(0);
            var lightMode = new ShaderTagId("LightMode");
            for (int p = 0; p < sub.PassCount; p++)
            {
                var pass = sub.GetPass(p);
                string lm = pass.FindTagValue(lightMode).name;
                if (string.Equals(lm, "ForwardBase", StringComparison.OrdinalIgnoreCase)) lm = "ForwardBase";
                else if (string.Equals(lm, "ForwardAdd", StringComparison.OrdinalIgnoreCase)) lm = "ForwardAdd";
                else if (string.Equals(lm, "ShadowCaster", StringComparison.OrdinalIgnoreCase)) lm = "ShadowCaster";
                string[] set = lm == "ForwardBase" ? new[] { "DIRECTIONAL", "SHADOWS_SCREEN", "LIGHTPROBE_SH" } : lm == "ForwardAdd" ? new[] { "POINT" } : lm == "ShadowCaster" ? new[] { "SHADOWS_DEPTH" } : null;
                if (set == null) continue;
                foreach (var st in new[] { ShaderType.Vertex, ShaderType.Fragment })
                {
                    if (!pass.HasShaderStage(st)) continue;
                    var r = pass.CompileVariant(st, kw.Concat(set).ToArray(), ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
                    if (r.Success) continue;
                    DevLog?.AppendLine($"  [dev] {pass.Name} {st} {string.Join(" ", kw.Concat(set))}: " + string.Join(" | ", r.Messages.Select(x => x.message + " (" + Path.GetFileName(x.file) + ":" + x.line + ")")));
                    return false;
                }
            }
            return true;
        }

        // ---------------------------------------------------------------- mask packing
        // masks the shader reads one channel of (that channel), and only through LUMI_SAMPLE / LUMI_SAMPLE_LOD
        static readonly Dictionary<string, int> PackChannel = new Dictionary<string, int>
        {
            { "_ALMask", 0 }, { "_AnisoMask", 0 }, { "_Bump2Mask", 0 }, { "_BumpMask", 0 }, { "_ClearCoatMask", 0 }, { "_ClearCoatSmoothnessMap", 0 },
            { "_ContactShadowMask", 0 }, { "_DetailMask", 0 }, { "_EdgeTintMask", 0 }, { "_EmissionMask", 0 }, { "_EyeGuardMask", 0 },
            { "_EyeParallaxMask", 0 }, { "_FaceSDFMask", 0 }, { "_GlitterMask", 0 }, { "_MainColorAdjustMask", 0 }, { "_MetallicMap", 0 },
            { "_PCSSReceiveMask", 0 }, { "_RimShadeMask", 0 }, { "_SSAOMask", 0 }, { "_ShadowMaskTex", 0 }, { "_SheenMask", 0 },
            { "_SmoothnessMap", 0 }, { "_SpecularMask", 0 }, { "_WetnessMask", 0 }, { "_OcclusionMap", 1 }, { "_ParallaxMap", 1 },
        };

        // upload: masks the variant reads, set on every material of the group and the same size within a material, by fours
        public static bool PackMasks { get => EditorPrefs.GetBool("MitToon.Build.PackMasks", true); set => EditorPrefs.SetBool("MitToon.Build.PackMasks", value); }

        public static bool PackCompress = true;   // tests: off to check the values exactly

        static List<string[]> PlanPacks(IList<Material> group, HashSet<string> animProps)
        {
            var res = new List<string[]>();
            var sh = group[0].shader;
            var used = MitToonBuildOptimizer.UsedTextures(sh, group[0].shaderKeywords);
            if (used == null) return res;
            var cands = PackChannel.Keys.Where(n => used.Contains(n) && sh.FindPropertyIndex(n) >= 0 &&
                                                    (animProps == null || !animProps.Contains(n)) &&
                                                    group.All(m => m.GetTexture(n) is Texture2D t && t.dimension == TextureDimension.Tex2D))
                                        .OrderBy(n => n, StringComparer.Ordinal).ToList();
            var packs = new List<List<string>>();
            foreach (var n in cands)
            {
                var p = packs.FirstOrDefault(pk => pk.Count < 4 && group.All(m => SameSize(m.GetTexture(pk[0]), m.GetTexture(n))));
                if (p == null) packs.Add(p = new List<string>());
                p.Add(n);
            }
            return packs.Where(p => p.Count >= 2).Take(4).Select(p => p.ToArray()).ToList();
        }

        static bool SameSize(Texture a, Texture b) => a.width == b.width && a.height == b.height;

        // the input with the packed masks read from their pack: a struct with the texture's sampling methods stands in for
        // each mask (the shader code stays as it is), returning the mask's pack channel in every component
        static string PackedInput(string input, List<string[]> packs)
        {
            if (packs.Count == 0) return input;
            var packed = new HashSet<string>(packs.SelectMany(p => p));
            int cb = input.IndexOf("CBUFFER_END", StringComparison.Ordinal);
            var decl = new Regex(@"^Texture2D\s+([^;(){}]*);", RegexOptions.Multiline);
            int last = -1;
            string head = input.Substring(0, cb), tail = input.Substring(cb);
            tail = decl.Replace(tail, m =>
            {
                var keep = m.Groups[1].Value.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0 && !packed.Contains(x)).ToList();
                return keep.Count == 0 ? "" : "Texture2D " + string.Join(", ", keep) + ";";
            });
            foreach (Match m in decl.Matches(tail)) last = m.Index + m.Length;
            if (last < 0) return input;
            var sb = new StringBuilder("\n// ---- packed masks\n");
            for (int i = 0; i < packs.Count; i++)
            {
                string tex = "_MitToonPack" + i;
                sb.Append("Texture2D ").Append(tex).Append(";\n");
                for (int k = 0; k < packs[i].Length; k++)
                {
                    string n = packs[i][k], c = new string("rgba"[k], 4), t = "LumiPacked" + n;
                    sb.Append("struct ").Append(t).Append(" { float pad; ")
                      .Append("float4 Sample(SamplerState s, float2 uv) { return ").Append(tex).Append(".Sample(s, uv).").Append(c).Append("; } ")
                      .Append("float4 SampleLevel(SamplerState s, float2 uv, float l) { return ").Append(tex).Append(".SampleLevel(s, uv, l).").Append(c).Append("; } ")
                      .Append("float4 SampleBias(SamplerState s, float2 uv, float b) { return ").Append(tex).Append(".SampleBias(s, uv, b).").Append(c).Append("; } };\n")
                      .Append("static ").Append(t).Append(' ').Append(n).Append(";\n");
                }
            }
            return head + tail.Insert(last, sb.ToString());
        }

        // the material's masks into its pack textures (shared by materials with the same masks); the masks are unlinked
        public static void ApplyPacks(Material c, List<string[]> packs, Action<Texture2D> saveTex, Dictionary<string, Texture2D> cache)
        {
            for (int i = 0; i < packs.Count; i++)
            {
                var srcs = packs[i].Select(n => c.GetTexture(n) as Texture2D).ToArray();
                string key = string.Join("|", packs[i].Zip(srcs, (n, t) => PackChannel[n] + ":" + (t != null ? t.GetInstanceID() : 0)));
                if (cache == null || !cache.TryGetValue(key, out var tex))
                {
                    tex = Pack(srcs, packs[i].Select(n => PackChannel[n]).ToArray());
                    // in the game: no second copy in main memory, and mips streamed as the masks it replaces
                    var so = new SerializedObject(tex);
                    so.FindProperty("m_IsReadable").boolValue = false;
                    so.FindProperty("m_StreamingMipmaps").boolValue = true;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    saveTex?.Invoke(tex);
                    if (cache != null) cache[key] = tex;
                }
                c.SetTexture("_MitToonPack" + i, tex);
                foreach (var n in packs[i]) c.SetTexture(n, null);
            }
        }

        // the values the shader reads (an sRGB mask decoded to linear, as sampling does), one mask per channel; BC7, own mips
        static Texture2D Pack(Texture2D[] srcs, int[] channels)
        {
            int w = srcs[0].width, h = srcs[0].height;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true, true) { name = "MitToonPackedMasks_" + srcs[0].name, wrapMode = srcs[0].wrapMode, filterMode = srcs[0].filterMode, anisoLevel = srcs[0].anisoLevel };
            var prev = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D read = null;
            try
            {
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                read = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                // Work directly in the CPU copies. ReadPixels already populated mip 0.
                var dst = tex.GetPixelData<byte>(0);
                for (int k = 0; k < srcs.Length; k++)
                {
                    Graphics.Blit(srcs[k], rt);
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                    var src = read.GetPixelData<byte>(0);
                    for (int j = k, c = channels[k]; j < dst.Length; j += 4, c += 4)
                        dst[j] = src[c];
                }
                for (int k = srcs.Length; k < 4; k++)
                    for (int j = k; j < dst.Length; j += 4) dst[j] = 255;
                tex.Apply(true);
                // Two masks fit in BC5, three or four need BC7.
                if (PackCompress && w % 4 == 0 && h % 4 == 0)
                    EditorUtility.CompressTexture(tex, srcs.Length <= 2 ? TextureFormat.BC5 : TextureFormat.BC7, TextureCompressionQuality.Best);
            }
            catch
            {
                Object.DestroyImmediate(tex);
                throw;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (read != null) Object.DestroyImmediate(read);
            }
            return tex;
        }

        // the settings that are the same on every material of the group and that no animation changes, as HLSL values
        // (vectors as float4, the declaration's type picks its part)
        public static Dictionary<string, Vector4> Constants(IList<Material> group, HashSet<string> animProps)
        {
            var sh = group[0].shader;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var res = new Dictionary<string, Vector4>();
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                string p = sh.GetPropertyName(i);
                var type = sh.GetPropertyType(i);
                string name = type == ShaderPropertyType.Texture ? p + "_ST" : p;
                if (animProps != null && animProps.Contains(name)) continue;
                Vector4 Value(Material m)
                {
                    switch (type)
                    {
                        case ShaderPropertyType.Color:
                            var c = m.GetColor(p);
                            if (linear && (sh.GetPropertyFlags(i) & ShaderPropertyFlags.HDR) == 0) c = c.linear;   // an HDR color is stored linear already
                            return c;
                        case ShaderPropertyType.Vector: return m.GetVector(p);
                        case ShaderPropertyType.Int: return new Vector4(m.GetInteger(p), 0, 0, 0);
                        case ShaderPropertyType.Texture:
                            var s = m.GetTextureScale(p); var o = m.GetTextureOffset(p);
                            return new Vector4(s.x, s.y, o.x, o.y);
                        default: return new Vector4(m.GetFloat(p), 0, 0, 0);
                    }
                }
                var v = Value(group[0]);
                // Vector4.operator == is approximate and can collapse distinct material settings.
                int j = 1;
                while (j < group.Count && Value(group[j]).Equals(v)) j++;
                if (j == group.Count) res[name] = v;
            }
            return res;
        }

        // MitToonInput.hlsl with the baked settings out of the material buffer and declared as constants after it
        static string BakedInput(string input, Dictionary<string, Vector4> consts, out int baked)
        {
            var lines = input.Split('\n').ToList();
            int s0 = lines.FindIndex(l => l.StartsWith("CBUFFER_START")), s1 = lines.FindIndex(l => l.StartsWith("CBUFFER_END"));
            var body = new List<string>();
            var after = new List<string>();
            string acc = "";
            for (int i = s0 + 1; i < s1; i++)
            {
                string code = (acc + " " + lines[i].Split(new[] { "//" }, StringSplitOptions.None)[0].Trim()).Trim();
                if (code.Length > 0 && !code.EndsWith(";")) { acc = code; continue; }
                acc = "";
                if (code.Length == 0) continue;
                var m = Regex.Match(code, @"^(float[234]?|half[234]?|int|uint)\s+(.+);$");
                if (!m.Success) { body.Add(lines[i]); continue; }
                string rest = Declare(m.Groups[1].Value, m.Groups[2].Value, consts, after);
                if (rest != null) body.Add("    " + rest);
            }
            baked = after.Count;
            var outL = lines.Take(s0 + 1).Concat(body).Concat(new[] { lines[s1] }).Concat(after).Concat(lines.Skip(s1 + 1));
            return string.Join("\n", outL);
        }

        // one declaration: its baked names go to the constants, returns what is left of it (null: nothing)
        static string Declare(string type, string names, Dictionary<string, Vector4> consts, List<string> constants)
        {
            var keep = new List<string>();
            foreach (var raw in names.Split(','))
            {
                string n = raw.Trim();
                if (!n.Contains("[") && consts.TryGetValue(n, out var v)) constants.Add("static const " + type + " " + n + " = " + Literal(type, v) + ";");
                else keep.Add(n);
            }
            return keep.Count > 0 ? type + " " + string.Join(", ", keep) + ";" : null;
        }

        // MitToonFur.hlsl with its baked settings as constants
        static string BakedFur(string text, Dictionary<string, Vector4> consts) =>
            Regex.Replace(text, @"^(float[234]?)\s+(_\w+(?:\s*,\s*_\w+)*);", m =>
            {
                var lines = new List<string>();
                string rest = Declare(m.Groups[1].Value, m.Groups[2].Value, consts, lines);
                if (rest != null) lines.Add(rest);
                return string.Join("\n", lines);
            }, RegexOptions.Multiline);

        static string Literal(string type, Vector4 v)
        {
            string F(float f) => float.IsNaN(f) ? "0" : float.IsPositiveInfinity(f) ? "3.0e38" : float.IsNegativeInfinity(f) ? "-3.0e38" : f.ToString("R", Ci);
            if (type == "int" || type == "uint") return ((int)v.x).ToString(Ci);
            int n = type.Length > 0 && char.IsDigit(type[type.Length - 1]) ? type[type.Length - 1] - '0' : 1;
            if (n == 1) return F(v.x);
            var parts = new[] { F(v.x), F(v.y), F(v.z), F(v.w) }.Take(n);
            return type + "(" + string.Join(", ", parts) + ")";
        }

        static string Hash(string s)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 5).Replace("-", "");
        }
    }
}
