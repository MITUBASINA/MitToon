using System;
using UnityEngine;

namespace MitToon.Editor
{
    // Presets. "Style" presets set the look (toon amount, screen space effects, grading) and should be applied to every
    // material of an avatar. "Material" presets only change the surface of one material and can be stacked on a style.
    // Values follow common material categories (skin / hair / cloth / clear coat / anisotropic / wetness) and filmic grading,
    // plus game / VTuber cel techniques (face SDF, ILM, depth rim, stencil hair see-through).
    public static class MitToonPresets
    {
        public struct Cat { public string jp, en; }
        public struct Preset { public string id, jp, en; public Cat category; public Action<Material> apply; }

        static readonly Cat Style = new Cat { jp = "スタイル (全マテリアル共通)", en = "Style (all materials)" };
        static readonly Cat Mat = new Cat { jp = "素材", en = "Material" };
        static readonly Cat Stencil = new Cat { jp = "ステンシル", en = "Stencil" };
        static readonly Cat Fx = new Cat { jp = "宝石 / ファー / AudioLink", en = "Gem / Fur / AudioLink" };
        static readonly Cat Light = new Cat { jp = "軽さ優先", en = "Performance First" };

        // to the Gem / Fur shader (or back); the queue follows the new shader unless it was set by hand
        static void Sw(Material m, string name)
        {
            var sh = Shader.Find(name);
            if (sh != null && m.shader != sh) MitToonShaderGUI.ChangeShader(m, sh);
        }
        static void Glass(Material m, float facet, float blur, float disp, float thick)
        {
            Sw(m, MitToonShaderGUI.GemShader);
            F(m, "_RefractStrength", 1); F(m, "_RefractIOR", 1.55f); F(m, "_RefractRoughness", blur); F(m, "_RefractDispersion", disp);
            F(m, "_RefractThickness", thick); F(m, "_RefractFacet", facet); F(m, "_Smoothness", blur > 0 ? 0.6f : 0.95f); F(m, "_Metallic", 0);
            F(m, "_UseClearCoat", 1); F(m, "_ClearCoatSmoothness", 0.98f); F(m, "_NoiseBlur", 0);
            F(m, "_GemInnerReflect", 0); F(m, "_GemSparkle", 0); F(m, "_GemAbsorb", 0); F(m, "_GemEnvContrast", 1);
        }
        // len in m; mode 0 transparent, 1 cutout, 2 two pass (lilToon's fur modes)
        static void Fur(Material m, float len, float layers, float rootWidth, float gravity, float wind, float random, int mode)
        {
            Sw(m, MitToonShaderGUI.FurShader);
            if (m.HasProperty("_FurVector")) m.SetVector("_FurVector", new Vector4(0, 0, 1, len));
            F(m, "_FurLayerNum", layers); F(m, "_FurRootOffset", -rootWidth); F(m, "_FurGravity", gravity);
            F(m, "_FurWind", wind); F(m, "_FurRandomize", random); F(m, "_FurRenderMode", mode); F(m, "_NoiseBlur", 0);
            MitToonShaderGUI.EnsureFurNoise(m);
            MitToonShaderGUI.ApplyFurMode(m, true);
        }
        static void AL(Material m, float glow, float rim, float hue, float bounce, float outline)
        {
            F(m, "_UseALSolo", 1); F(m, "_ALStrength", glow); F(m, "_ALReactRim", rim); F(m, "_ALReactHue", hue);
            F(m, "_ALReactBounce", bounce); F(m, "_ALReactOutline", outline);
        }

        static void F(Material m, string n, float v) { if (m.HasProperty(n)) m.SetFloat(n, v); }
        static void C(Material m, string n, Color c) { if (m.HasProperty(n)) m.SetColor(n, c); }

        static void Grade(Material m, float mode, float exposure, float contrast, float sat, float vibrance)
        {
            F(m, "_UseTonemap", mode > 0 ? 1 : 0); F(m, "_TonemapMode", mode); F(m, "_Exposure", exposure);
            F(m, "_Contrast", contrast); F(m, "_Saturation", sat); F(m, "_Vibrance", vibrance);
            F(m, "_Temperature", 0); F(m, "_Tint", 0); C(m, "_ShadowTint", Color.white); C(m, "_HighlightTint", Color.white);
            RichGI(m);
        }

        // MitToon GI defaults shared by every style: robust in flat / probe-less / dark worlds
        static void RichGI(Material m)
        {
            F(m, "_AmbientShape", 0.6f); F(m, "_EnvNormalize", 0.5f); F(m, "_VirtualKeyLight", 1); F(m, "_SpecEnergyComp", 1);
            F(m, "_ReflCubeMode", 0); F(m, "_LightSoftLimit", 0.5f);
            F(m, "_UseLightVolumes", 1);
        }

        // Style presets start from the shader defaults of every look related property, so switching styles never leaves
        // features of the previous style behind (textures, masks and per material settings are not touched).
        static readonly string[] StyleProps =
        {
            "_ToonAmount", "_ShadowBorder", "_ShadowBlur", "_Shadow2ndBlur", "_Shadow2ndColor", "_ShadowBorderColor", "_ShadowBorderRange",
            "_ShadowColor", "_ShadowEnvStrength", "_LightMinLimit", "_LightMaxLimit", "_SpecularToony", "_SpecularStrength", "_EnvReflStrength",
            "_UseRim", "_RimMode", "_RimFresnelPower", "_RimBorder", "_RimBlur", "_RimLightDir", "_RimShadowMask", "_RimColor",
            "_RimDepthWidth", "_RimDepthThreshold", "_UseSSAO", "_SSAOStrength", "_SSAODirect",
            "_UseSoftShadow", "_ShadowSmoothness", "_UseContactShadow", "_UseDepthShadow", "_DepthShadowWidth", "_DepthShadowStrength",
            "_AmbientFlatten", "_HybridAmount", "_HybridLitGradient", "_HybridShadeVolume", "_HybridEnvTint",
            "_RichWrap", "_RichTerminatorColor", "_RichColorDepth", "_RichShadowSaturation", "_RichSoftSpec", "_RichSoftSpecRoughness",
            "_RichGloss", "_RichAmbientRim", "_QShadowComplement", "_WorldAdapt",
            "_LightColorMode", "_LightMapMode", "_AutoShadowColor",
            "_UseRim2", "_Rim2Color", "_Rim2Border", "_Rim2Blur", "_Rim2FresnelPower", "_Rim2LightDir", "_Rim2ShadowMask",
            "_RimMainStrength", "_RimLitSideOnly", "_Shadow2ndBorder", "_SSAOColor",
        };
        static void ResetStyle(Material m)
        {
            var sh = m.shader;
            foreach (var n in StyleProps)
            {
                int i = sh.FindPropertyIndex(n);
                if (i < 0) continue;
                var t = sh.GetPropertyType(i);
                if (t == UnityEngine.Rendering.ShaderPropertyType.Color || t == UnityEngine.Rendering.ShaderPropertyType.Vector)
                    m.SetVector(n, sh.GetPropertyDefaultVectorValue(i));
                else if (t == UnityEngine.Rendering.ShaderPropertyType.Float || t == UnityEngine.Rendering.ShaderPropertyType.Range)
                    m.SetFloat(n, sh.GetPropertyDefaultFloatValue(i));
            }
            // left by "classic" of earlier versions: a matcap without an image, it only adds white
            if (m.HasProperty("_MatCapTex") && m.GetTexture("_MatCapTex") == null && m.GetFloat("_MatCapBlend") == 1 && m.GetColor("_MatCapColor") == ClassicSphere)
                F(m, "_UseMatCap", 0);
        }
        static readonly Color ClassicSphere = new Color(1, 1, 1, 0.6f);

        public static readonly Preset[] All =
        {
            // ---------------------------------------------------------------- styles
            new Preset { id = "anime", category = Style, jp = "アニメ トゥーン", en = "Anime Toon", apply = m =>
            {
                ResetStyle(m);
                F(m, "_AutoShadowColor", 0.5f);
                F(m, "_ToonAmount", 1); F(m, "_ShadowBlur", 0.05f); F(m, "_SpecularToony", 0.7f); F(m, "_SpecularStrength", 0.4f);
                F(m, "_EnvReflStrength", 0.3f); F(m, "_UseSoftShadow", 1);
                F(m, "_UseRim", 1); F(m, "_RimFresnelPower", 3.5f);
                Grade(m, 0, 0, 1, 1, 0);
            }},
            new Preset { id = "game", category = Style, jp = "ゲーム / VTuber 風 (セル + 深度リム + 髪の影)", en = "Game / VTuber Cel (depth rim + hair shadow)", apply = m =>
            {
                ResetStyle(m);
                F(m, "_AutoShadowColor", 0.4f); F(m, "_LightColorMode", 3);
                F(m, "_ToonAmount", 1); F(m, "_ShadowBlur", 0.015f); F(m, "_Shadow2ndBlur", 0.02f);
                C(m, "_Shadow2ndColor", new Color(0.68f, 0.66f, 0.79f, 0.35f));
                C(m, "_ShadowBorderColor", new Color(1f, 0.5f, 0.42f, 0.35f)); F(m, "_ShadowBorderRange", 0.04f);
                F(m, "_ShadowEnvStrength", 0.15f); F(m, "_AmbientFlatten", 0.5f); F(m, "_LightMinLimit", 0.12f); F(m, "_LightMaxLimit", 1.1f);
                F(m, "_SpecularToony", 1); F(m, "_SpecularStrength", 0.6f); F(m, "_EnvReflStrength", 0.2f);
                F(m, "_UseRim", 1); F(m, "_RimMode", 1); F(m, "_RimDepthWidth", 0.35f); F(m, "_RimDepthThreshold", 0.08f);
                C(m, "_RimColor", new Color(1f, 0.95f, 0.92f, 0.45f)); F(m, "_RimLightDir", 0.7f); F(m, "_RimShadowMask", 0.8f);
                F(m, "_UseSoftShadow", 1); F(m, "_ShadowSmoothness", 0.2f);
                F(m, "_UseDepthShadow", 1); F(m, "_DepthShadowWidth", 0.8f); F(m, "_DepthShadowStrength", 0.8f);
                Grade(m, 5, 0.1f, 1.05f, 1.05f, 0.15f);
            }},
            new Preset { id = "toonreal", category = Style, jp = "トゥーン + リアル質感 (3D アニメ風)", en = "Toon + Real Material (3D anime)", apply = m =>
            {
                ResetStyle(m);
                F(m, "_AutoShadowColor", 0.5f);
                F(m, "_ToonAmount", 1); F(m, "_ShadowBlur", 0.05f); F(m, "_ShadowEnvStrength", 0.45f);
                F(m, "_HybridAmount", 1); F(m, "_HybridLitGradient", 0.4f); F(m, "_HybridShadeVolume", 0.6f); F(m, "_HybridEnvTint", 0.3f);
                F(m, "_SpecularToony", 0.3f); F(m, "_SpecularStrength", 0.8f); F(m, "_EnvReflStrength", 0.6f);
                F(m, "_RichSoftSpec", 0.35f); F(m, "_RichSoftSpecRoughness", 0.55f); F(m, "_RichGloss", 0.45f); F(m, "_RichAmbientRim", 0.3f);
                C(m, "_ShadowBorderColor", new Color(1f, 0.45f, 0.35f, 0.35f)); F(m, "_ShadowBorderRange", 0.06f);
                F(m, "_UseSoftShadow", 1); F(m, "_ShadowSmoothness", 0.25f); F(m, "_UseContactShadow", 1);
                F(m, "_UseRim", 1); F(m, "_RimFresnelPower", 5f); F(m, "_RimBorder", 0.55f); F(m, "_RimBlur", 1f); F(m, "_RimLightDir", 0.8f);
                C(m, "_RimColor", new Color(1f, 0.97f, 0.95f, 0.18f)); F(m, "_RimShadowMask", 0.8f);
                Grade(m, 3, 0.35f, 1.05f, 1.08f, 0.15f);
            }},
            // high quality MMD video look: bright and punchy cel shading, shadows that keep the colour of the surface (warm on
            // skin, lilac on white cloth), a crisp white rim on every silhouette (depth rim, toward the light) plus a soft cool
            // rim on the other side, hair shadow on the face, light colourful AO and a vivid grade
            new Preset { id = "mmdpv", category = Style, jp = "MMD 動画風 (明るいセル + 白リム)", en = "MMD Video (bright cel + white rim)", apply = m =>
            {
                ResetStyle(m);
                F(m, "_CompatShading", 0); F(m, "_HDRPShading", 0); F(m, "_ShadowModel", 0); F(m, "_RimModel", 0);   // MitToon's own cel shading (also after a lilToon conversion)
                F(m, "_AutoShadowColor", 0.45f); F(m, "_LightColorMode", 3);
                F(m, "_ToonAmount", 1); F(m, "_ShadowBlur", 0.03f); F(m, "_Shadow2ndBorder", 0.2f); F(m, "_Shadow2ndBlur", 0.06f);
                C(m, "_Shadow2ndColor", new Color(0.72f, 0.7f, 0.9f, 0.35f));
                C(m, "_ShadowBorderColor", new Color(1f, 0.5f, 0.45f, 0.3f)); F(m, "_ShadowBorderRange", 0.04f);
                F(m, "_RichShadowSaturation", 0.4f); F(m, "_RichColorDepth", 0.2f); C(m, "_RichTerminatorColor", new Color(1f, 0.5f, 0.4f, 0.15f));
                F(m, "_ShadowEnvStrength", 0.2f); F(m, "_AmbientFlatten", 0.5f); F(m, "_LightMinLimit", 0.18f); F(m, "_LightMaxLimit", 1.2f);
                F(m, "_SpecularToony", 0.9f); F(m, "_SpecularStrength", 0.5f); F(m, "_EnvReflStrength", 0.25f);
                // rim 1: crisp white edge on the silhouette, mostly on the lit side
                F(m, "_UseRim", 1); F(m, "_RimMode", 1); F(m, "_RimDepthWidth", 0.45f); F(m, "_RimDepthThreshold", 0.06f);
                C(m, "_RimColor", new Color(1f, 1f, 1f, 0.75f)); F(m, "_RimLightDir", 0.45f); F(m, "_RimShadowMask", 0.4f);
                // rim 2: soft cool fresnel glow around the rest of the outline
                F(m, "_UseRim2", 1); C(m, "_Rim2Color", new Color(0.7f, 0.82f, 1f, 0.35f)); F(m, "_Rim2Border", 0.62f); F(m, "_Rim2Blur", 0.35f);
                F(m, "_Rim2FresnelPower", 3.5f); F(m, "_Rim2LightDir", 0); F(m, "_Rim2ShadowMask", 0);
                F(m, "_UseSoftShadow", 1); F(m, "_ShadowSmoothness", 0.15f); F(m, "_UseContactShadow", 1);
                F(m, "_UseDepthShadow", 1); F(m, "_DepthShadowWidth", 0.8f); F(m, "_DepthShadowStrength", 0.7f);
                F(m, "_UseSSAO", 1); F(m, "_SSAOStrength", 0.45f); C(m, "_SSAOColor", new Color(0.35f, 0.25f, 0.36f));
                Grade(m, 5, 0.2f, 1.06f, 1.08f, 0.1f);
            }},
            new Preset { id = "semireal", category = Style, jp = "リアル寄りアニメ", en = "Semi Realistic", apply = m =>
            {
                ResetStyle(m);
                F(m, "_ToonAmount", 0.45f); F(m, "_SpecularToony", 0); F(m, "_SpecularStrength", 1); F(m, "_EnvReflStrength", 1);
                F(m, "_ShadowBlur", 0.18f); F(m, "_ShadowEnvStrength", 0.5f);
                F(m, "_UseSSAO", 1); F(m, "_SSAOStrength", 1.2f); C(m, "_SSAOColor", new Color(0.14f, 0.07f, 0.06f));
                F(m, "_UseSoftShadow", 1); F(m, "_ShadowSmoothness", 0.6f); F(m, "_UseContactShadow", 1);
                F(m, "_UseRim", 1); C(m, "_RimColor", new Color(0.5f, 0.45f, 0.45f, 0.5f)); F(m, "_RimBlur", 0.8f);
                Grade(m, 3, 0.55f, 1.1f, 1.05f, 0.2f);
            }},
            new Preset { id = "realistic", category = Style, jp = "リアル (PBR)", en = "Realistic (PBR)", apply = m =>
            {
                ResetStyle(m);
                F(m, "_ToonAmount", 0); F(m, "_SpecularToony", 0); F(m, "_SpecularStrength", 1); F(m, "_EnvReflStrength", 1.1f);
                F(m, "_UseSSAO", 1); F(m, "_SSAOStrength", 1.3f); F(m, "_SSAODirect", 0.4f); C(m, "_SSAOColor", new Color(0.1f, 0.05f, 0.05f));
                F(m, "_UseSoftShadow", 1); F(m, "_UseContactShadow", 1); F(m, "_UseRim", 0);
                Grade(m, 4, 0.45f, 1.1f, 1f, 0.1f);
            }},
            new Preset { id = "classic", category = Style, jp = "クラシック トゥーン (スフィア加算)", en = "Classic Toon (add sphere)", apply = m =>
            {
                ResetStyle(m);
                F(m, "_LightColorMode", 2);
                F(m, "_ToonAmount", 1); F(m, "_ShadowBlur", 0.08f); C(m, "_ShadowColor", new Color(0.86f, 0.82f, 0.88f));
                F(m, "_SpecularToony", 0.5f);
                // the sphere needs an image: an empty matcap is plain white
                if (m.HasProperty("_MatCapTex") && m.GetTexture("_MatCapTex") != null) { F(m, "_UseMatCap", 1); F(m, "_MatCapBlend", 1); C(m, "_MatCapColor", ClassicSphere); }
                F(m, "_UseRim", 0);
                Grade(m, 0, 0, 1, 1, 0);
            }},

            new Preset { id = "pastel", category = Style, jp = "パステル / ふんわり (やわらかい影)", en = "Pastel / Soft (gentle shading)", apply = m =>
            {
                ResetStyle(m);
                F(m, "_AutoShadowColor", 0.7f); F(m, "_ToonAmount", 0.85f); F(m, "_ShadowBlur", 0.3f); F(m, "_LightMinLimit", 0.2f);
                F(m, "_SpecularToony", 0.5f); F(m, "_SpecularStrength", 0.2f); F(m, "_EnvReflStrength", 0.2f); F(m, "_UseSoftShadow", 1);
                F(m, "_UseRim", 1); F(m, "_RimFresnelPower", 2.5f); C(m, "_RimColor", new Color(1f, 0.95f, 0.98f, 0.5f));
                Grade(m, 0, 0, 1, 1, 0);
            }},
            new Preset { id = "comic", category = Style, jp = "コミック (くっきり影 + 強いハイライト)", en = "Comic (hard shadow + strong highlight)", apply = m =>
            {
                ResetStyle(m);
                F(m, "_AutoShadowColor", 0.3f); F(m, "_ToonAmount", 1); F(m, "_ShadowBlur", 0.005f); F(m, "_Shadow2ndBlur", 0.005f);
                F(m, "_ShadowEnvStrength", 0.1f); F(m, "_AmbientFlatten", 0.7f);
                F(m, "_SpecularToony", 1); F(m, "_SpecularStrength", 0.7f); F(m, "_EnvReflStrength", 0.1f);
                F(m, "_UseRim", 0);
                Grade(m, 0, 0, 1, 1, 0);
            }},
            // ---------------------------------------------------------------- materials
            new Preset { id = "skin", category = Mat, jp = "肌 (SSS)", en = "Skin (SSS)", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.5f); F(m, "_Reflectance", 0.42f);
                F(m, "_UseSSS", 1); C(m, "_SSSColor", new Color(1f, 0.35f, 0.2f)); F(m, "_SSSStrength", 0.8f); F(m, "_SSSWrap", 0.5f);
                F(m, "_SSSCurvature", 0.5f); F(m, "_TransmissionStrength", 0.6f);
                C(m, "_ShadowColor", new Color(0.93f, 0.75f, 0.73f)); C(m, "_ShadowBorderColor", new Color(1f, 0.35f, 0.25f, 0.6f));
                F(m, "_ShadowBorderRange", 0.08f); F(m, "_UseBacklight", 1); C(m, "_BacklightColor", new Color(1f, 0.6f, 0.45f, 0.6f));
                C(m, "_SSAOColor", new Color(0.2f, 0.05f, 0.04f));
            }},
            new Preset { id = "skinanime", category = Mat, jp = "肌 (アニメ)", en = "Skin (anime)", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.3f); F(m, "_SpecularStrength", 0.2f); F(m, "_UseSSS", 0);
                C(m, "_ShadowColor", new Color(0.96f, 0.78f, 0.76f)); C(m, "_ShadowBorderColor", new Color(1f, 0.45f, 0.35f, 0.5f));
                F(m, "_ShadowBorderRange", 0.05f);
            }},
            new Preset { id = "face", category = Mat, jp = "顔 (滑らかな影 / SDF)", en = "Face (smooth shadow / SDF)", apply = m =>
            {
                // SDF when a face shadow map is assigned, otherwise a spherical normal smooths the face shading
                bool sdf = m.HasProperty("_FaceSDFTex") && m.GetTexture("_FaceSDFTex") != null;
                F(m, "_UseFaceSDF", sdf ? 1 : 0); F(m, "_FaceSDFBlur", 0.02f);
                F(m, "_UseSphereNormal", sdf ? 0 : 1); F(m, "_SphereNormalStrength", 0.7f); F(m, "_Smoothness", 0.3f); F(m, "_SpecularStrength", 0.1f);
                F(m, "_UseContactShadow", 1); F(m, "_ReceiveShadowStrength", 0.6f);
                C(m, "_ShadowColor", new Color(0.96f, 0.78f, 0.76f));
            }},
            new Preset { id = "hair", category = Mat, jp = "髪 (天使の輪)", en = "Hair (angel ring)", apply = m =>
            {
                // no shift map: the procedural ring needs no texture
                bool tex = m.HasProperty("_AnisoShiftMap") && m.GetTexture("_AnisoShiftMap") != null;
                F(m, "_UseAngelRing", tex ? 0 : 1); C(m, "_AngelColor", new Color(1f, 0.97f, 0.95f, 0.55f)); F(m, "_AngelHeight", 0.35f);
                F(m, "_AngelWidth", 0.07f); F(m, "_AngelBreakup", 0.5f);
                F(m, "_UseAniso", tex ? 1 : 0); F(m, "_AnisoMode", 0); F(m, "_AnisoTangent", 1); F(m, "_Smoothness", 0.6f);
                C(m, "_Aniso1Color", new Color(0.55f, 0.55f, 0.55f)); F(m, "_Aniso1Shift", 0.1f); F(m, "_Aniso1Exponent", 300);
                C(m, "_Aniso2Color", new Color(0.6f, 0.5f, 0.45f)); F(m, "_Aniso2Shift", -0.25f); F(m, "_Aniso2Exponent", 40);
                F(m, "_SpecularStrength", 0.5f); F(m, "_UseContactShadow", 1);
            }},
            new Preset { id = "eye", category = Mat, jp = "瞳 (角膜クリアコート)", en = "Eye (cornea clear coat)", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.2f); F(m, "_ShadowStrength", 0.35f); F(m, "_ReceiveShadowStrength", 0.3f);
                F(m, "_UseClearCoat", 1); F(m, "_ClearCoat", 1); F(m, "_ClearCoatSmoothness", 0.98f); F(m, "_EnvReflStrength", 1.2f);
                F(m, "_UseRim", 0); F(m, "_SSAODirect", 0); F(m, "_UseEyeGuard", 1);
            }},
            new Preset { id = "cotton", category = Mat, jp = "布 (コットン)", en = "Cloth (cotton)", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.15f); F(m, "_Reflectance", 0.4f); F(m, "_SpecularStrength", 0.4f);
                F(m, "_UseSheen", 1); C(m, "_SheenColor", new Color(0.25f, 0.25f, 0.25f)); F(m, "_SheenRoughness", 0.6f);
            }},
            new Preset { id = "velvet", category = Mat, jp = "布 (ベルベット)", en = "Cloth (velvet)", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.1f); F(m, "_SpecularStrength", 0.2f);
                F(m, "_UseSheen", 1); C(m, "_SheenColor", new Color(0.7f, 0.7f, 0.7f)); F(m, "_SheenRoughness", 0.3f);
            }},
            new Preset { id = "satin", category = Mat, jp = "布 (サテン)", en = "Cloth (satin)", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.7f); F(m, "_UseAniso", 1); F(m, "_AnisoMode", 1); F(m, "_Anisotropy", 0.7f);
                C(m, "_Aniso1Color", Color.white); F(m, "_UseSheen", 1); C(m, "_SheenColor", new Color(0.3f, 0.3f, 0.3f)); F(m, "_SheenRoughness", 0.4f);
            }},
            new Preset { id = "leather", category = Mat, jp = "レザー", en = "Leather", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.5f); F(m, "_Reflectance", 0.45f); F(m, "_SpecularStrength", 0.8f);
                F(m, "_UseClearCoat", 1); F(m, "_ClearCoat", 0.3f); F(m, "_ClearCoatSmoothness", 0.7f);
            }},
            new Preset { id = "latex", category = Mat, jp = "ラテックス / 光沢プラスチック", en = "Latex / Glossy Plastic", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.8f); F(m, "_SpecularStrength", 1.2f);
                F(m, "_UseClearCoat", 1); F(m, "_ClearCoat", 1); F(m, "_ClearCoatSmoothness", 0.95f); F(m, "_EnvReflStrength", 1.2f);
            }},
            new Preset { id = "metal", category = Mat, jp = "金属 (磨き)", en = "Metal (polished)", apply = m =>
            {
                F(m, "_Metallic", 1); F(m, "_Smoothness", 0.85f); F(m, "_EnvReflStrength", 1.2f); F(m, "_UseAniso", 0);
            }},
            new Preset { id = "brushed", category = Mat, jp = "金属 (ヘアライン)", en = "Metal (brushed)", apply = m =>
            {
                F(m, "_Metallic", 1); F(m, "_Smoothness", 0.7f); F(m, "_UseAniso", 1); F(m, "_AnisoMode", 1); F(m, "_Anisotropy", 0.85f);
                C(m, "_Aniso1Color", Color.white);
            }},
            new Preset { id = "wet", category = Mat, jp = "濡れ (Wetness)", en = "Wet", apply = m =>
            {
                F(m, "_Wetness", 0.8f); F(m, "_EnvReflStrength", 1.2f);
            }},
            new Preset { id = "gem", category = Mat, jp = "宝石 / ラメ", en = "Gem / Glitter", apply = m =>
            {
                F(m, "_Smoothness", 0.9f); F(m, "_UseClearCoat", 1); F(m, "_ClearCoatSmoothness", 0.98f);
                F(m, "_UseGlitter", 1); F(m, "_GlitterRandomColor", 0.4f);
            }},

            new Preset { id = "pearl", category = Mat, jp = "パール / 玉虫色", en = "Pearl / Iridescent", apply = m =>
            {
                F(m, "_Smoothness", 0.8f); F(m, "_UseIridescence", 1); F(m, "_IridStrength", 0.6f); F(m, "_IridScale", 2.5f);
                F(m, "_IridSpecOnly", 0.5f); F(m, "_UseClearCoat", 1); F(m, "_ClearCoatSmoothness", 0.95f);
            }},
            new Preset { id = "hologram", category = Mat, jp = "ホログラム", en = "Hologram", apply = m =>
            {
                F(m, "_UseHologram", 1); F(m, "_HoloStrength", 0.6f); F(m, "_HoloAlpha", 0.6f); F(m, "_UseEmission", 0);
            }},
            new Preset { id = "sketch", category = Mat, jp = "線画ハッチング", en = "Sketch Hatching", apply = m =>
            {
                F(m, "_UseHatch", 1); F(m, "_HatchDensity", 140); F(m, "_HatchCross", 0.6f); F(m, "_UseCurvature", 1);
            }},
            new Preset { id = "inkline", category = Mat, jp = "手描き線 (入り抜き + FPS)", en = "Hand drawn line (taper + FPS)", apply = m =>
            {
                F(m, "_UseInkLine", 1); F(m, "_InkWidth", 1.6f); F(m, "_InkTaper", 1.5f);
                F(m, "_UseFPSMode", 1); F(m, "_FPSTarget", 0); F(m, "_FPSRate", 12); F(m, "_FPSAmp", 0.15f); F(m, "_FPSWidthJitter", 0.35f);
            }},

            new Preset { id = "rubber", category = Mat, jp = "ゴム (マット)", en = "Rubber (matte)", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.35f); F(m, "_SpecularStrength", 0.3f); F(m, "_EnvReflStrength", 0.25f); F(m, "_UseClearCoat", 0);
            }},
            new Preset { id = "ceramic", category = Mat, jp = "陶器 / セラミック", en = "Ceramic", apply = m =>
            {
                F(m, "_Metallic", 0); F(m, "_Smoothness", 0.8f); F(m, "_UseClearCoat", 1); F(m, "_ClearCoatSmoothness", 0.96f); F(m, "_EnvReflStrength", 0.8f);
            }},
            new Preset { id = "glass", category = Mat, jp = "ガラス (後ろが透ける / Gem に切替)", en = "Glass (see-through, to Gem)", apply = m => Glass(m, 0, 0, 0.04f, 2) },
            new Preset { id = "plush", category = Mat, jp = "ぬいぐるみ (短い毛 / Fur に切替)", en = "Plush (short fur, to Fur)", apply = m => Fur(m, 0.006f, 2, 1, 0.1f, 0.03f, 0.2f, 1) },

            // ---------------------------------------------------------------- gem / fur / AudioLink
            new Preset { id = "gemcut", category = Fx, jp = "宝石 (カット面 + 虹色)", en = "Gem (cut facets + fire)", apply = m => { Glass(m, 0.7f, 0, 0.15f, 4); F(m, "_GemInnerReflect", 0.6f); F(m, "_GemSparkle", 1.5f); } },
            new Preset { id = "frosted", category = Fx, jp = "すりガラス", en = "Frosted Glass", apply = m => Glass(m, 0, 0.5f, 0, 2) },
            new Preset { id = "crystal", category = Fx, jp = "水晶 (厚く強い屈折)", en = "Crystal (thick, strong bend)", apply = m => { Glass(m, 0.3f, 0, 0.08f, 10); F(m, "_RefractIOR", 1.9f); F(m, "_GemInnerReflect", 0.4f); F(m, "_GemAbsorb", 0.5f); } },
            new Preset { id = "furshort", category = Fx, jp = "ファー (短毛)", en = "Fur (short)", apply = m => Fur(m, 0.008f, 2, 1, 0.15f, 0.05f, 0.2f, 2) },
            new Preset { id = "furlong", category = Fx, jp = "ファー (長毛 / ふさふさ)", en = "Fur (long, fluffy)", apply = m => Fur(m, 0.03f, 3, 1, 0.4f, 0.2f, 0.4f, 2) },
            new Preset { id = "furback", category = Fx, jp = "通常の MitToon に戻す", en = "Back to MitToon", apply = m => { if (MitToonShaderGUI.IsGem(m) || MitToonShaderGUI.IsFur(m)) Sw(m, MitToonShaderGUI.BaseShaderName); } },
            new Preset { id = "alsubtle", category = Fx, jp = "AudioLink: さりげなく (リムだけ脈打つ)", en = "AudioLink: subtle (rim pulse only)", apply = m => AL(m, 0, 0.8f, 0, 0, 0) },
            new Preset { id = "alparty", category = Fx, jp = "AudioLink: ノリノリ (色・ふくらみ・輪郭線)", en = "AudioLink: party (hue, bounce, outline)", apply = m => AL(m, 1, 1.5f, 0.25f, 0.4f, 1) },
            new Preset { id = "aloff", category = Fx, jp = "AudioLink: 反応を切る", en = "AudioLink: reactions off", apply = m =>
            {
                // its own glow, if it was in use, stays
                F(m, "_ALReactRim", 0); F(m, "_ALReactHue", 0); F(m, "_ALReactBounce", 0); F(m, "_ALReactOutline", 0);
                if (m.HasProperty("_ALStrength") && m.GetFloat("_ALStrength") <= 0) F(m, "_UseALSolo", 0);
            }},

            // ---------------------------------------------------------------- performance first
            new Preset { id = "litebalance", category = Light, jp = "バランス (見た目をほぼ保って軽く)", en = "Balanced (lighter, look kept)", apply = m =>
            {
                F(m, "_SSAOSamples", 4); F(m, "_SoftShadowSamples", 4); F(m, "_ContactShadowSteps", 4); F(m, "_PCSSSamples", 16);
                F(m, "_NoiseBlurSamples", 8); F(m, "_NoiseBlurDistance", 5); F(m, "_SSAOMaxDistance", 8); F(m, "_ContactShadowMaxDistance", 8);
                F(m, "_LVLite", 1); F(m, "_FurLodDistance", 6);
            }},
            new Preset { id = "litemax", category = Light, jp = "最軽量 (画面効果をすべてオフ)", en = "Lightest (all screen effects off)", apply = m =>
            {
                F(m, "_UseSSAO", 0); F(m, "_UseSoftShadow", 0); F(m, "_UseContactShadow", 0); F(m, "_UseDepthShadow", 0); F(m, "_UseOffsetRim", 0);
                F(m, "_RimMode", 0); F(m, "_RichAmbientRimMode", 0);   // the depth rim becomes the plain one
                F(m, "_NoiseBlur", 0); F(m, "_PCSSSamples", 8); F(m, "_LVLite", 1); F(m, "_FurLayerNum", 1); F(m, "_FurLodDistance", 4);
            }},
            new Preset { id = "litefar", category = Light, jp = "遠くで軽く (近くは高画質)", en = "Light When Far (full quality up close)", apply = m =>
            {
                F(m, "_SSAOMaxDistance", 6); F(m, "_ContactShadowMaxDistance", 6); F(m, "_NoiseBlurDistance", 6); F(m, "_FurLodDistance", 6);
            }},

            // ---------------------------------------------------------------- stencil
            new Preset { id = "stencileye", category = Stencil, jp = "前髪透け: 目・眉 側", en = "Hair see-through: eyes / brows", apply = m =>
            {
                St(m, 1, 47); m.renderQueue = 2001;
            }},
            new Preset { id = "stencilhair", category = Stencil, jp = "前髪透け: 前髪 側", en = "Hair see-through: bangs", apply = m =>
            {
                St(m, 2, 47); m.renderQueue = Mathf.Max(MitToonShaderGUI.ModeQueue(m), 2002);   // cutout / transparent bangs keep their later queue
            }},
            new Preset { id = "stencilreset", category = Stencil, jp = "ステンシル解除", en = "Reset stencil", apply = m =>
            {
                St(m, 0, 0); m.renderQueue = MitToonShaderGUI.ModeQueue(m);
            }},
        };

        // the normal, outline and transparent stencils together (they were one before the split); mode: 0 off, 1 writer, 2 reader
        static void St(Material m, int mode, float r)
        {
            foreach (var g in MitToonShaderGUI.StencilGroups) MitToonShaderGUI.SetStencilMode(m, g, mode, r);
            F(m, "_StencilSplit", 1);
        }
        public static void Apply(Material m, string id) => Apply(new[] { m }, id);
        public static void Apply(Material[] mats, string id)
        {
            foreach (var m in mats)
            {
                foreach (var p in All) if (p.id == id) p.apply(m);
                MitToonShaderGUI.SyncKeywords(m);
                UnityEditor.EditorUtility.SetDirty(m);
            }
            MitToonShadowLight.EnablePCSSWhereShadowLight(mats);   // keep the avatar's shadow light working (one look at the scene for all)
        }
    }
}
