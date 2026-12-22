using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MitToon.Editor
{
    public static class MitToonOutlineBaker
    {
        // in the project's Assets (MitToon itself is a package), so the MitToon package never carries someone's baked meshes
        const string BakeRoot = "Assets/MitToon_UserData";
        const string BakeDir = BakeRoot + "/BakedOutline";

        static bool EnsureBakeDir()
        {
            if (!AssetDatabase.IsValidFolder(BakeRoot)) AssetDatabase.CreateFolder("Assets", "MitToon_UserData");
            if (!AssetDatabase.IsValidFolder(BakeDir)) AssetDatabase.CreateFolder(BakeRoot, "BakedOutline");
            return true;
        }

        // Averages normals of vertices sharing a position (hard edges, UV seams) and stores the result in tangent space
        // in the vertex color RGB. Outline "Normal Source = Vertex Color" then gives unbroken outlines like game shaders.
        [MenuItem("Tools/MitToon/アウトライン用スムーズ法線をベイク (Bake Smooth Normals)")]
        public static void BakeSelection()
        {
            if (!EnsureBakeDir()) return;
            var rends = Selection.gameObjects.SelectMany(go => go.GetComponentsInChildren<Renderer>(true)).Distinct()
                .Where(r => r is SkinnedMeshRenderer || r.GetComponent<MeshFilter>() != null).ToList();
            ReportBake(BakeAll(rends));
        }

        // Inspector button: bakes every scene mesh that uses the material
        public static void BakeForMaterials(Material[] materials)
        {
            var rends = MitToonSceneUtil.RenderersUsing(materials).Where(r => r is SkinnedMeshRenderer || r.GetComponent<MeshFilter>() != null).ToList();
            if (rends.Count == 0) { MitToonSceneUtil.NotFound(); return; }
            if (!MitToonSceneUtil.Confirm("次のメッシュにスムーズ法線をベイクします (頂点カラーを上書き)。", "Bake smoothed normals into:", rends)) return;
            if (!EnsureBakeDir()) return;
            ReportBake(BakeAll(rends));
        }

        // features that read the mesh tangent; a renderer whose materials use none of them gets the smooth normal in the tangent
        public static bool NeedsTangents(Material m)
        {
            if (m == null || m.shader == null || !m.shader.name.StartsWith("MitToon/")) return m != null;   // other shaders: keep their tangents
            bool On(string p) => m.HasProperty(p) && m.GetFloat(p) > 0.5f;
            float F(string p) => m.HasProperty(p) ? m.GetFloat(p) : 0;
            return On("_UseBumpMap") || On("_UseBump2") || On("_UseDetail") || On("_UseParallax") || On("_UseAniso") || On("_UseMatCapBump")
                || (F("_ClearCoatNormalScale") > 0.001f && m.HasProperty("_ClearCoatNormalMap") && m.GetTexture("_ClearCoatNormalMap") != null)
                || (F("_EyeParallax") > 0.0001f && On("_UseEyeGuard"))
                || On("_OutlinePlane");   // the plane outline's edge directions are decoded through the real tangent frame
        }

        // Smooth normals go into the tangent when nothing needs the tangent: skinned like the normal, so both sides of a hard
        // edge stay together when bones bend (PhysBones). The vertex color form is decoded through each vertex's own
        // tangent frame, and blended (linear) skinning bends those frames differently, which opens cracks in thick outlines.
        // A material shared with a renderer that needs its tangents keeps every renderer on the vertex color form.
        static int BakeAll(List<Renderer> rends)
        {
            var tangentMode = rends.ToDictionary(r => r, r => !r.sharedMaterials.Any(NeedsTangents));
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (var m in rends.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct())
                {
                    var users = rends.Where(r => r.sharedMaterials.Contains(m)).ToList();
                    if (users.Any(r => !tangentMode[r]) && users.Any(r => tangentMode[r]))
                    {
                        foreach (var r in users) tangentMode[r] = false;
                        changed = true;
                    }
                }
            }
            int count = rends.Count(r => BakeRenderer(r, tangentMode[r]));
            foreach (var m in rends.SelectMany(r => r.sharedMaterials).Where(m => m != null && m.HasProperty("_OutlineNormalSource")).Distinct())
            {
                Undo.RecordObject(m, "MitToon Bake Smooth Normals");
                m.SetFloat("_OutlineNormalSource", rends.Where(r => r.sharedMaterials.Contains(m)).All(r => tangentMode[r]) ? 1 : 2);
                EditorUtility.SetDirty(m);
            }
            return count;
        }

        static bool BakeRenderer(Renderer r, bool tangentMode)
        {
            var mats = r.sharedMaterials;
            if (r is SkinnedMeshRenderer smr)
            {
                var m = Bake(smr.sharedMesh, mats, tangentMode);
                if (m == null) return false;
                Undo.RecordObject(smr, "MitToon Bake Smooth Normals");
                smr.sharedMesh = m;
                return true;
            }
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null) return false;
            var mm = Bake(mf.sharedMesh, mats, tangentMode);
            if (mm == null) return false;
            Undo.RecordObject(mf, "MitToon Bake Smooth Normals");
            mf.sharedMesh = mm;
            return true;
        }

        static void ReportBake(int count)
        {
            EditorUtility.DisplayDialog("MitToon", count > 0
                ? $"{count} 個のメッシュにベイクしました。アウトラインの「法線のソース」も設定しました。\n(法線マップなどを使わないメッシュは接線に、使うメッシュは頂点カラーに焼いています)"
                : "ベイクできるメッシュが見つかりません (法線と接線が必要です)。", "OK");
        }

        // width of the outline per vertex as the shader computes it from the material (mask x vertex color A), or -1 when nothing varies
        // legacy: baked by a version that did not keep the original alpha, A already is the finished width (never multiplied again)
        static float[] Widths(Mesh src, Material[] mats, Color[] old, bool legacy)
        {
            var uv = src.uv;
            var w = Enumerable.Repeat(1f, src.vertexCount).ToArray();
            bool any = false;
            var cache = new Dictionary<Texture, Texture2D>();
            for (int sub = 0; sub < src.subMeshCount && sub < mats.Length; sub++)
            {
                var m = mats[sub];
                if (m == null || !m.HasProperty("_OutlineWidthMask")) continue;
                var tex = m.GetTexture("_OutlineWidthMask");
                float vcw = m.HasProperty("_OutlineVertexColorWidth") ? m.GetFloat("_OutlineVertexColorWidth") : 0;
                if (tex == null && vcw <= 0) continue;
                any = true;
                bool keep = legacy && vcw > 0 && m.GetFloat("_OutlineWidthBaked") > 0.5f;
                if (keep) Debug.LogWarning("[MitToon] " + src.name + " / " + m.name + ": このメッシュは以前の版でベイクされ、元の頂点カラー A が残っていないため、線の太さは前回のまま保ちました。マスクの変更を反映するには、元のメッシュに戻してからベイクしてください。", m);
                Vector2 ts = m.GetTextureScale("_OutlineWidthMask"), to = m.GetTextureOffset("_OutlineWidthMask");
                Texture2D rd = null;
                if (tex != null && !cache.TryGetValue(tex, out rd)) cache[tex] = rd = Readable(tex);
                foreach (int i in src.GetTriangles(sub).Distinct())
                {
                    float x = 1;
                    if (rd != null && uv.Length == w.Length) x = rd.GetPixelBilinear(uv[i].x * ts.x + to.x, uv[i].y * ts.y + to.y).r;   // tiling like the shader
                    float a = old.Length == w.Length ? old[i].a : 1f;
                    w[i] = keep ? a : x * Mathf.Lerp(1, a, vcw);
                }
            }
            foreach (var t in cache.Values) if (t != null) Object.DestroyImmediate(t);
            return any ? w : null;
        }

        static Texture2D Readable(Texture tex)
        {
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Graphics.Blit(tex, rt);
            var rd = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false, true);
            var prev = RenderTexture.active; RenderTexture.active = rt;
            rd.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0); rd.Apply();
            RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
            return rd;
        }

        // open (boundary) edges of the submeshes whose material has the plane outline: per welded position on one, the sum
        // of the in-plane outward directions of its open edges (weighted by length), an id (1..) and the id of the next
        // position along the open edge (so the shader can tell an open edge from a diagonal between two edge positions).
        // Duplicated back faces of a double-sided plane are counted once, so their edges still count as open. Null when no
        // material uses it.
        static Dictionary<Vector3Int, (Vector3 o, int id, int next)> PlaneEdges(Mesh src, Material[] mats, Vector3[] verts, System.Func<Vector3, Vector3Int> key)
        {
            Dictionary<Vector3Int, (Vector3 o, int id, int next)> res = null;
            var nextKey = new Dictionary<Vector3Int, Vector3Int>();
            for (int sub = 0; sub < src.subMeshCount && sub < mats.Length; sub++)
            {
                var m = mats[sub];
                if (m == null || !m.HasProperty("_OutlinePlane") || m.GetFloat("_OutlinePlane") < 0.5f) continue;
                var tri = src.GetTriangles(sub);
                var faces = new HashSet<(Vector3Int, Vector3Int, Vector3Int)>();
                var edges = new Dictionary<(Vector3Int, Vector3Int), (int n, Vector3 o, Vector3Int from, Vector3Int to)>();
                for (int t = 0; t + 2 < tri.Length; t += 3)
                {
                    var p = new[] { verts[tri[t]], verts[tri[t + 1]], verts[tri[t + 2]] };
                    var k = new[] { key(p[0]), key(p[1]), key(p[2]) };
                    if (k[0] == k[1] || k[1] == k[2] || k[0] == k[2]) continue;
                    var sk = k.OrderBy(v => v.x).ThenBy(v => v.y).ThenBy(v => v.z).ToArray();
                    if (!faces.Add((sk[0], sk[1], sk[2]))) continue;
                    // (normalized by hand: Vector3.normalized returns zero below 1e-5, which small triangles of a fine mesh reach)
                    var fn = Vector3.Cross(p[1] - p[0], p[2] - p[0]);
                    float fl = fn.magnitude;
                    if (fl > 1e-20f) fn /= fl;
                    for (int e = 0; e < 3; e++)
                    {
                        Vector3 a = p[e], b = p[(e + 1) % 3], c = p[(e + 2) % 3];
                        var o = Vector3.Cross(b - a, fn);
                        float ol = o.magnitude;
                        o = ol > 1e-20f ? o / ol : Vector3.zero;
                        if (Vector3.Dot(o, c - a) > 0) o = -o;
                        o *= (b - a).magnitude;
                        var ek = Compare(k[e], k[(e + 1) % 3]) < 0 ? (k[e], k[(e + 1) % 3]) : (k[(e + 1) % 3], k[e]);
                        if (edges.TryGetValue(ek, out var ev)) edges[ek] = (ev.n + 1, ev.o + o, ev.from, ev.to);
                        else edges[ek] = (1, o, k[e], k[(e + 1) % 3]);   // direction along the triangle's winding
                    }
                }
                res ??= new Dictionary<Vector3Int, (Vector3 o, int id, int next)>();
                foreach (var kv in edges)
                {
                    if (kv.Value.n != 1) continue;
                    foreach (var vk in new[] { kv.Value.from, kv.Value.to })
                    {
                        if (res.TryGetValue(vk, out var acc)) res[vk] = (acc.o + kv.Value.o, acc.id, 0);
                        else res[vk] = (kv.Value.o, res.Count + 1, 0);
                    }
                    nextKey[kv.Value.from] = kv.Value.to;
                }
            }
            if (res != null)
                foreach (var kv in nextKey) { var e = res[kv.Key]; res[kv.Key] = (e.o, e.id, res[kv.Value].id); }
            return res;
        }

        // The bake replaces the vertex color A by the finished width. The original A is kept in the baked asset's .meta (editor
        // only, not uploaded), so baking again starts from it instead of multiplying the mask twice.
        const string AlphaTag = "MitToonOutlineAlpha:";
        static string PackAlpha(Color[] colors, int count)
        {
            var raw = new byte[count * 4];
            for (int i = 0; i < count; i++) System.BitConverter.GetBytes(colors.Length == count ? colors[i].a : 1f).CopyTo(raw, i * 4);
            using (var ms = new System.IO.MemoryStream())
            {
                using (var z = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal)) z.Write(raw, 0, raw.Length);
                return AlphaTag + System.Convert.ToBase64String(ms.ToArray());
            }
        }
        // null: nothing kept, or the vertex count changed
        static float[] OriginalAlpha(Mesh mesh, out string packed)
        {
            packed = null;
            var imp = AssetDatabase.IsMainAsset(mesh) ? AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(mesh)) : null;
            if (imp == null || imp.userData == null || !imp.userData.StartsWith(AlphaTag)) return null;
            try
            {
                using (var ms = new System.IO.MemoryStream(System.Convert.FromBase64String(imp.userData.Substring(AlphaTag.Length))))
                using (var z = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionMode.Decompress))
                using (var o = new System.IO.MemoryStream())
                {
                    z.CopyTo(o);
                    var raw = o.ToArray();
                    if (raw.Length != mesh.vertexCount * 4) return null;
                    packed = imp.userData;
                    return Enumerable.Range(0, mesh.vertexCount).Select(i => System.BitConverter.ToSingle(raw, i * 4)).ToArray();
                }
            }
            catch (System.Exception) { return null; }
        }

        static int Compare(Vector3Int a, Vector3Int b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y != b.y ? a.y.CompareTo(b.y) : a.z.CompareTo(b.z);

        static Mesh Bake(Mesh src, Material[] mats = null, bool tangentMode = false)
        {
            if (src == null) return null;
            var normals = src.normals;
            var tangents = src.tangents;
            var verts = src.vertices;
            if (normals.Length == 0) return null;
            // a mesh baked into its tangent before: get real tangents back
            bool hadSmoothTangent = tangents.Length == verts.Length && verts.Length > 0
                && Enumerable.Range(0, verts.Length).Average(i => Mathf.Abs(Vector3.Dot(normals[i].normalized, ((Vector3)tangents[i]).normalized))) > 0.5f;
            if (tangents.Length != verts.Length || hadSmoothTangent)
            {
                if (src.uv.Length != verts.Length) return null;
                var tmp = Object.Instantiate(src);
                tmp.RecalculateTangents();
                tangents = tmp.tangents;
                Object.DestroyImmediate(tmp);
            }

            var sum = new Dictionary<Vector3Int, Vector3>();
            Vector3Int Key(Vector3 p) => new Vector3Int(Mathf.RoundToInt(p.x * 10000), Mathf.RoundToInt(p.y * 10000), Mathf.RoundToInt(p.z * 10000));
            for (int i = 0; i < verts.Length; i++)
            {
                var k = Key(verts[i]);
                sum.TryGetValue(k, out var s);
                sum[k] = s + normals[i];
            }
            // plane outline, UV7: x the open edge outward direction (angle in the tangent plane), y the next position's id
            // along the open edge, z this position's id (0 inside), w = 4 (baked: a mesh without UV7 reads other values)
            var edgeOut = mats != null ? PlaneEdges(src, mats, verts, Key) : null;
            Vector4[] edgeUV = null;
            if (edgeOut != null)
            {
                edgeUV = new Vector4[verts.Length];
                for (int i = 0; i < verts.Length; i++)
                {
                    edgeUV[i] = new Vector4(0, 0, 0, 4);
                    if (!edgeOut.TryGetValue(Key(verts[i]), out var ed)) continue;
                    var eo = ed.o;
                    if (eo.sqrMagnitude < 1e-24f) continue;
                    var n = normals[i].normalized;
                    var t = new Vector3(tangents[i].x, tangents[i].y, tangents[i].z).normalized;
                    var b = Vector3.Cross(n, t) * tangents[i].w;
                    var d = new Vector2(Vector3.Dot(eo, t), Vector3.Dot(eo, b));
                    float dl = d.magnitude;
                    if (dl > 1e-20f) edgeUV[i] = new Vector4(Mathf.Atan2(d.y, d.x), ed.next, ed.id, 4);
                }
            }
            var old = src.colors;
            bool rebake = AssetDatabase.GetAssetPath(src).StartsWith(BakeDir + "/");
            var alpha0 = OriginalAlpha(src, out var packed);
            if (alpha0 != null && old.Length == alpha0.Length) for (int i = 0; i < old.Length; i++) old[i].a = alpha0[i];
            else if (!rebake) packed = PackAlpha(old, verts.Length);
            // the width (mask x vertex color A) averaged over vertices on one position, so UV seams do not tear the outline
            var widths = mats != null ? Widths(src, mats, old, rebake && alpha0 == null) : null;
            var wsum = new Dictionary<Vector3Int, (float s, int n)>();
            if (widths != null)
                for (int i = 0; i < verts.Length; i++)
                {
                    var k = Key(verts[i]);
                    wsum.TryGetValue(k, out var e);
                    wsum[k] = (e.s + widths[i], e.n + 1);
                }
            var colors = new Color[verts.Length];
            var outTangents = new Vector4[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                var n = normals[i].normalized;
                var t = new Vector3(tangents[i].x, tangents[i].y, tangents[i].z).normalized;
                var b = Vector3.Cross(n, t) * tangents[i].w;
                var sv = sum[Key(verts[i])];
                var sm = sv.sqrMagnitude > 1e-6f ? sv.normalized : n;   // a double-sided plane's normals cancel out
                var ts = new Vector3(Vector3.Dot(sm, t), Vector3.Dot(sm, b), Vector3.Dot(sm, n));
                float a = old.Length == verts.Length ? old[i].a : 1f;
                if (widths != null) { var e = wsum[Key(verts[i])]; a = e.s / e.n; }
                if (tangentMode)
                {
                    // tangent = smooth normal; the color keeps its RGB, A holds the width as above
                    var oc = old.Length == verts.Length && !hadSmoothTangent ? old[i] : Color.white;
                    colors[i] = new Color(oc.r, oc.g, oc.b, a);
                    outTangents[i] = new Vector4(sm.x, sm.y, sm.z, 1);
                }
                else
                {
                    colors[i] = new Color(ts.x * 0.5f + 0.5f, ts.y * 0.5f + 0.5f, ts.z * 0.5f + 0.5f, a);
                    outTangents[i] = tangents[i];
                }
            }

            if (mats != null)
                foreach (var m in mats)
                    if (m != null && m.HasProperty("_OutlineWidthBaked"))
                    {
                        Undo.RecordObject(m, "MitToon Bake Smooth Normals");
                        m.SetFloat("_OutlineWidthBaked", widths != null ? 1 : 0);
                        EditorUtility.SetDirty(m);
                    }

            // baking a baked mesh again (new mask, older version): update it in place instead of stacking copies
            if (rebake)
            {
                Undo.RecordObject(src, "MitToon Bake Smooth Normals");
                src.colors = colors;
                src.tangents = outTangents;
                if (edgeUV != null) src.SetUVs(7, edgeUV);
                EditorUtility.SetDirty(src);
                AssetDatabase.SaveAssets();
                return src;
            }
            var dst = Object.Instantiate(src);
            dst.name = src.name + "_MitToonSmooth";
            dst.colors = colors;
            dst.tangents = outTangents;
            if (edgeUV != null) dst.SetUVs(7, edgeUV);
            var path = AssetDatabase.GenerateUniqueAssetPath($"{BakeDir}/{dst.name}.asset");
            AssetDatabase.CreateAsset(dst, path);
            AssetDatabase.SaveAssets();
            var importer = AssetImporter.GetAtPath(path);
            if (importer != null && packed != null) { importer.userData = packed; AssetDatabase.WriteImportSettingsIfDirty(path); }
            return dst;
        }

        // Face SDF needs object axes that follow the head: make the head bone the root bone of the face renderer.
        // The face renderers are found from the material, no hierarchy selection needed.
        public static void SetRootBoneToHead(Material[] materials)
        {
            var list = FaceRenderersNotOnHead(materials);
            if (list.Count == 0)
            {
                EditorUtility.DisplayDialog("MitToon", "このマテリアルを使っている Humanoid アバターの SkinnedMeshRenderer で、Root Bone が Head でないものはシーンにありません。\n" +
                    "No SkinnedMeshRenderer of a Humanoid avatar in the open scenes uses this material without Head as its Root Bone.", "OK");
                return;
            }
            if (!MitToonSceneUtil.Confirm("次のメッシュの Root Bone を Head にします (表示範囲と顔の正面 / 上の向きも合わせて変換します)。",
                    "Set Root Bone to Head on (bounds and face forward / up are converted too):", list.Select(x => x.smr))) return;
            ApplyRootBoneToHead(list, materials);
        }

        // renderers using these materials whose root bone is not yet the avatar's Head
        public static List<(SkinnedMeshRenderer smr, Transform head)> FaceRenderersNotOnHead(Material[] materials)
        {
            var list = new List<(SkinnedMeshRenderer smr, Transform head)>();
            foreach (var r in MitToonSceneUtil.RenderersUsing(materials))
            {
                if (!(r is SkinnedMeshRenderer smr)) continue;
                var anim = MitToonSceneUtil.AvatarRoot(r.transform).GetComponent<Animator>();
                var head = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
                if (head != null && smr.rootBone != head) list.Add((smr, head));
            }
            return list;
        }

        public static void ApplyRootBoneToHead(List<(SkinnedMeshRenderer smr, Transform head)> list, Material[] materials)
        {
            if (list.Count == 0) return;
            // the face axes are given in the old root's space: keep the same directions in the head's space, through the
            // bind pose (the rest pose the mesh was skinned in) so a posed head (turned, animated) does not skew them
            var smr0 = list[0].smr;
            var oldRoot0 = smr0.rootBone != null ? smr0.rootBone : smr0.transform;
            int iOld = System.Array.IndexOf(smr0.bones, oldRoot0), iHead = System.Array.IndexOf(smr0.bones, list[0].head);
            var bp = smr0.sharedMesh != null ? smr0.sharedMesh.bindposes : null;
            bool useBind = bp != null && iOld >= 0 && iHead >= 0 && iOld < bp.Length && iHead < bp.Length;
            foreach (var m in materials.Where(m => m != null && m.HasProperty("_FaceForward") && m.HasProperty("_FaceUp")))
            {
                Undo.RecordObject(m, "MitToon Root Bone To Head");
                Vector3 Conv(Vector3 v) => (useBind ? bp[iHead].MultiplyVector(bp[iOld].inverse.MultiplyVector(v))
                                                    : list[0].head.InverseTransformDirection(oldRoot0.TransformDirection(v))).normalized;
                Vector3 f = m.GetVector("_FaceForward"), u = m.GetVector("_FaceUp");
                if (f.sqrMagnitude > 1e-8f) m.SetVector("_FaceForward", Conv(f));
                if (u.sqrMagnitude > 1e-8f) m.SetVector("_FaceUp", Conv(u));
                EditorUtility.SetDirty(m);
            }
            foreach (var (smr, head) in list)
            {
                Undo.RecordObject(smr, "MitToon Root Bone To Head");
                // bounds in the head's space: the mesh's bind pose box through the head's bind pose (exact, does not
                // depend on the current pose or grow on repeated use); else the old box's corners through the current pose.
                // A body sharing this renderer is then not culled when the head is off screen.
                var oldRoot = smr.rootBone != null ? smr.rootBone : smr.transform;
                var mesh = smr.sharedMesh;
                int ih = System.Array.IndexOf(smr.bones, head);
                var bps = mesh != null ? mesh.bindposes : null;
                bool bind = bps != null && ih >= 0 && ih < bps.Length;
                var lb = bind ? mesh.bounds : smr.localBounds;
                Vector3 ToHead(Vector3 p) => bind ? bps[ih].MultiplyPoint3x4(p) : head.InverseTransformPoint(oldRoot.TransformPoint(p));
                var nb = new Bounds(ToHead(lb.center), Vector3.zero);
                for (int i = 0; i < 8; i++)
                    nb.Encapsulate(ToHead(lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1))));
                nb.Expand(nb.size.magnitude * 0.05f);   // blend shapes may reach a little outside the bind pose box
                smr.rootBone = head;
                smr.localBounds = nb;
                EditorUtility.SetDirty(smr);
                Debug.Log("[MitToon] Root Bone を Head に設定しました: " + smr.name);
            }
        }
    }
}
