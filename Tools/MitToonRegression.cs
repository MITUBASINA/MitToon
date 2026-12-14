// Copy to Assets/Editor in a test project with MitToon and run -executeMethod MitToonRegression.Run.
// Outside the distributed package so it adds no scripts to an avatar project.
using System;
using System.Collections.Generic;
using System.Reflection;
using MitToon;
using MitToon.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

public static class MitToonRegression
{
    const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("MitToon regression: " + message);
    }

    public static void Run()
    {
        var m = new Material(Shader.Find("MitToon/MitToon"));
        var other = new Material(m);
        var clip = new AnimationClip();
        var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false, true);
        try
        {
            MaterialEditor.ApplyMaterialPropertyDrawers(m);
            Check(Array.IndexOf(m.shader.GetPropertyAttributes(m.shader.FindPropertyIndex("_NoiseBlurSamples")),
                                "Enum(High,16,Low,8)") >= 0, "blur sample enum");
            m.SetFloat("_NoiseBlur", 0.5f);
            for (int mode = 0; mode <= 6; mode++)
            {
                m.SetFloat("_RenderMode", mode);
                MitToonShaderGUI.SyncKeywords(m);
                Check(m.GetShaderPassEnabled("Always") == (mode <= 1), "blur grab in mode " + mode);
            }
            m.SetFloat("_RenderMode", 0);
            m.SetFloat("_CompatShading", 1);
            MitToonShaderGUI.SyncKeywords(m);
            Check(!m.GetShaderPassEnabled("Always"), "compatible blur");
            m.SetFloat("_CompatShading", 0);
            m.SetFloat("_UseSoftShadow", 0);
            MitToonShaderGUI.SyncKeywords(m);
            Check(!MitToonDepthLightSetup.UsesDepth(m), "idle depth");
            m.SetFloat("_RichAmbientRimMode", 1);
            m.SetFloat("_RichAmbientRim", 0.1f);
            Check(MitToonDepthLightSetup.UsesDepth(m), "ambient silhouette");
            m.SetFloat("_RichAmbientRim", 0);
            Check(!MitToonDepthLightSetup.UsesDepth(m), "zero rim");

            other.SetFloat("_Metallic", 0.000001f);
            m.SetFloat("_Metallic", 0);
            m.SetTexture("_MainTex", tex);
            other.SetTexture("_MainTex", tex);
            m.SetTextureOffset("_MainTex", new Vector2(0.25f, 0));
            other.SetTextureOffset("_MainTex", new Vector2(0.250001f, 0));
            Check(m.GetTextureOffset("_MainTex").x != other.GetTextureOffset("_MainTex").x, "UV test setup");
            var constants = MitToonShaderBake.Constants(new[] { m, other }, new HashSet<string> { "_Smoothness" });
            Check(!constants.ContainsKey("_Metallic"), "float folded at " + other.GetFloat("_Metallic"));
            Check(!constants.ContainsKey("_MainTex_ST"), "UV offset folded at " + other.GetTextureOffset("_MainTex").x);
            Check(!constants.ContainsKey("_Smoothness"), "animated property folded");
            Check(constants.ContainsKey("_Color"), "shared color not folded");

            var binding = EditorCurveBinding.PPtrCurve("", typeof(MeshRenderer), "material._MetallicMap");
            AnimationUtility.SetObjectReferenceCurve(clip, binding, new[] { new ObjectReferenceKeyframe { value = tex } });
            var props = new HashSet<string>();
            typeof(MitToonBuildOptimizer).GetMethod("AnimatedMaterials", PrivateStatic)
                .Invoke(null, new object[] { new[] { clip }, props });
            Check(props.Contains("_MetallicMap"), "texture curve");
            CheckPack(tex);

            m.shader = Shader.Find(MitToonShaderGUI.LiteShaderName);
            m.SetFloat("_UseRim", 1);
            m.SetFloat("_RimMode", 1);
            m.shaderKeywords = Array.Empty<string>();
            Check(MitToonDepthLightSetup.UsesDepth(m), "Lite rim");
            m.shader = Shader.Find(MitToonShaderGUI.GemShader);
            m.SetFloat("_NoiseBlur", 0);
            MitToonShaderGUI.SyncKeywords(m);
            Check(m.GetShaderPassEnabled("Always"), "gem refraction");
            Debug.Log("MitToon regression checks passed");
        }
        finally
        {
            Object.DestroyImmediate(m);
            Object.DestroyImmediate(other);
            Object.DestroyImmediate(clip);
            Object.DestroyImmediate(tex);
        }
    }

    static void CheckPack(Texture2D tex)
    {
        var pixels = new Color32[16];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32((byte)i, 42, 121, 199);
        tex.SetPixels32(pixels);
        tex.Apply();
        bool compress = MitToonShaderBake.PackCompress;
        Texture2D packed = null;
        try
        {
            MitToonShaderBake.PackCompress = false;
            packed = (Texture2D)typeof(MitToonShaderBake).GetMethod("Pack", PrivateStatic)
                .Invoke(null, new object[] { new[] { tex, tex, tex }, new[] { 1, 0, 3 } });
            var result = packed.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
                Check(result[i].Equals(new Color32(42, (byte)i, 199, 255)), "mask channels at " + i);
        }
        finally
        {
            MitToonShaderBake.PackCompress = compress;
            if (packed != null) Object.DestroyImmediate(packed);
        }
    }
}
